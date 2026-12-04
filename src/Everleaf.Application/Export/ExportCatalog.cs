using System.Collections.Immutable;
using System.Text.Json;
using Everleaf.Core.Domain;

namespace Everleaf.Application.Export;

/// <summary>显式注册导出器，验证快照及选项后产生可写出的计划；不加载未知程序集。</summary>
public sealed class ExportCatalog
{
    private readonly ImmutableDictionary<string, IManuscriptExporter> _exporters;
    public ImmutableArray<ExportDescriptor> Formats { get; }

    public ExportCatalog(IEnumerable<IManuscriptExporter> exporters)
    {
        ArgumentNullException.ThrowIfNull(exporters);
        var registered = ImmutableDictionary.CreateBuilder<string, IManuscriptExporter>(StringComparer.Ordinal);
        var formats = ImmutableArray.CreateBuilder<ExportDescriptor>();
        foreach (var exporter in exporters)
        {
            ArgumentNullException.ThrowIfNull(exporter);
            var descriptor = exporter.Descriptor;
            ArgumentNullException.ThrowIfNull(descriptor);
            if (string.IsNullOrWhiteSpace(descriptor.Id) || descriptor.Id.Any(character =>
                    !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character is not ('.' or '-' or '_')) ||
                string.IsNullOrWhiteSpace(descriptor.Name) || string.IsNullOrWhiteSpace(descriptor.MediaType) ||
                descriptor.Version is null || string.IsNullOrWhiteSpace(descriptor.Extension) ||
                !descriptor.Extension.StartsWith('.') || descriptor.Extension.IndexOfAny(['/', '\\']) >= 0)
                throw new ArgumentException("导出器描述无效。", nameof(exporters));
            if (!registered.TryAdd(descriptor.Id, exporter)) throw new ArgumentException($"重复导出器 ID：{descriptor.Id}", nameof(exporters));
            formats.Add(descriptor);
        }
        _exporters = registered.ToImmutable();
        Formats = formats.ToImmutable();
    }

    public WorkspaceResult<PreparedExport> Prepare(BookExport snapshot, ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExporterId is null || !_exporters.TryGetValue(request.ExporterId, out var exporter))
            return WorkspaceResult<PreparedExport>.Failure(new(WorkspaceErrorCode.NotFound, "没有注册此导出器。"));
        try
        {
            ArgumentNullException.ThrowIfNull(request.Options);
            foreach (var (key, value) in request.Options)
            {
                CanonicalJson.ValidateText(key);
                CanonicalJson.ValidateText(value);
            }
            ValidateSnapshot(snapshot);
            var warnings = exporter.Assess(snapshot, request.Options);
            if (warnings.IsDefault) throw new ArgumentException("导出器未返回初始化的损失报告。");
            var descriptor = Formats.Single(format => format.Id == request.ExporterId);
            return WorkspaceResult<PreparedExport>.Success(new(exporter, descriptor, snapshot, request.Options, warnings));
        }
        catch (NotSupportedException error) { return WorkspaceResult<PreparedExport>.Failure(new(WorkspaceErrorCode.UnsupportedFormat, error.Message)); }
        catch (InvalidDataException error) { return WorkspaceResult<PreparedExport>.Failure(new(WorkspaceErrorCode.InvalidData, error.Message)); }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            return WorkspaceResult<PreparedExport>.Failure(new(WorkspaceErrorCode.Validation, error.Message));
        }
    }

    private static void ValidateSnapshot(BookExport snapshot)
    {
        CanonicalJson.ValidateText(snapshot.Title);
        if (snapshot.Blocks.IsDefault) throw new ArgumentException("导出快照未初始化。");
        var blocks = new Dictionary<string, BlockSnapshot>(StringComparer.Ordinal);
        foreach (var block in snapshot.Blocks)
        {
            if (string.IsNullOrWhiteSpace(block.Id) || !blocks.TryAdd(block.Id, block))
                throw new InvalidDataException("导出快照含空 ID 或重复块 ID。");
            if (!Enum.IsDefined(block.Kind) || !Enum.IsDefined(block.State)) throw new NotSupportedException("未知块类型或状态。");
            _ = BlockAttributes.FromJson(block.AttributesJson);
            var body = BlockBody.Parse(block.Body.Json).Evaluate();
            if (body != block.Body) throw new InvalidDataException("正文、内容哈希、投影或字数不一致。");
        }
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in snapshot.Blocks)
        {
            var path = new HashSet<string>(StringComparer.Ordinal);
            BlockSnapshot? current = block;
            while (current is not null && !completed.Contains(current.Id))
            {
                if (!path.Add(current.Id)) throw new InvalidDataException("导出快照包含循环父子关系。");
                current = current.ParentId is { } parent ? blocks.GetValueOrDefault(parent) : null;
            }
            completed.UnionWith(path);
        }
    }
}

public sealed class PreparedExport
{
    private readonly IManuscriptExporter _exporter;
    private readonly BookExport _snapshot;
    private readonly ImmutableDictionary<string, string> _options;
    public ExportDescriptor Format { get; }
    public ImmutableArray<ExportWarning> Warnings { get; }

    internal PreparedExport(IManuscriptExporter exporter, ExportDescriptor format, BookExport snapshot,
        ImmutableDictionary<string, string> options, ImmutableArray<ExportWarning> warnings)
    {
        _exporter = exporter;
        _snapshot = snapshot;
        _options = options;
        Format = format;
        Warnings = warnings;
    }

    public async Task<WorkspaceResult<ExportReceipt>> WriteAsync(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite) return WorkspaceResult<ExportReceipt>.Failure(new(WorkspaceErrorCode.Validation, "输出流不可写。"));
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _exporter.WriteAsync(_snapshot, _options, output, cancellationToken).ConfigureAwait(false);
            return WorkspaceResult<ExportReceipt>.Success(new(Format, Warnings));
        }
        catch (OperationCanceledException) { return WorkspaceResult<ExportReceipt>.Failure(new(WorkspaceErrorCode.Cancelled, "导出已取消，输出可能不完整。")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return WorkspaceResult<ExportReceipt>.Failure(new(WorkspaceErrorCode.Io, error.Message));
        }
    }
}
