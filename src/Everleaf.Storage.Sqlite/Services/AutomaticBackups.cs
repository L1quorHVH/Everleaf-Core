using System.Globalization;
using System.Text.Json;
using Everleaf.Core.Domain;
using Everleaf.Core.Storage;

namespace Everleaf.Core.Services;

public sealed record BackupStatus(string? MirrorDirectory, DateTimeOffset? LastMirror, bool WaitingForMirror,
    bool MirrorOverdue, string? LocalError, string? MirrorError)
{
    public string? SettingsError { get; init; }
}

public sealed class AutomaticBackups
{
    private const string Prefix = "Everleaf-auto-";
    private const string TimestampFormat = "yyyyMMdd-HHmmssfff";
    private sealed record Preferences(string? MirrorDirectory, string? LastMirrorFile, DateTimeOffset? LastMirrorAt,
        DateTimeOffset? WaitingSince, bool RetryLocal = false, string? LastLocalFile = null);
    private sealed record BackupFile(string Path, DateTime Time);
    private readonly string _directory;
    private readonly string _backups;
    private readonly string _settings;
    private readonly object _sync = new();

    public AutomaticBackups(string dataDirectory)
    {
        _directory = Path.GetFullPath(dataDirectory);
        _backups = Path.Combine(_directory, "backups");
        _settings = Path.Combine(_directory, "backup-settings.json");
    }

    public void SetMirror(string? directory)
    {
        if (directory is not null)
        {
            directory = Path.GetFullPath(directory);
            if (LocalPathRules.IsWithin(_directory, directory))
                throw new ArgumentException("镜像目录必须在 Everleaf 数据目录之外。");
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("镜像目录当前不可用。");
        }
        lock (_sync) Save(Load() with { MirrorDirectory = directory, LastMirrorFile = null, LastMirrorAt = null, WaitingSince = null });
    }

    public BackupStatus Run(ManuscriptService service, bool atExit = false) => Run(service, DateTimeOffset.Now, atExit);

    public string? ReadMirrorDirectory()
    {
        lock (_sync) return Load().MirrorDirectory;
    }

    internal BackupStatus Run(ManuscriptService service, DateTimeOffset now, bool atExit = false, int dailyRetentionDays = 30)
    {
        if (dailyRetentionDays is < 1 or > 365) throw new ArgumentOutOfRangeException(nameof(dailyRetentionDays));
        if (service.IsReadOnly) throw new InvalidOperationException("只读库不执行自动备份。");
        lock (_sync)
        {
            Preferences settings;
            string? settingsError = null;
            try { settings = Load(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // 无法读取镜像设置时继续备份本机。保留原设置文件，以便修复后重试。
                settings = new(null, null, null, null);
                settingsError = error.Message;
            }
            string? localError = null;
            BackupFile? latest = null;
            try
            {
                Directory.CreateDirectory(_backups);
                var copies = ReadCopies();
                if (atExit || settings.RetryLocal || !copies.Any(file => file.Time.Date == now.Date))
                {
                    var name = Prefix + now.ToString(TimestampFormat, CultureInfo.InvariantCulture) + "-" + EntityIds.New() + ".zip";
                    var output = Path.Combine(_backups, name);
                    service.CreateBackup(output);
                    copies = ReadCopies();
                    // The wall clock can move backwards. Always protect and mirror this exact snapshot.
                    latest = copies.Single(file => file.Path == output);
                    Prune(copies, latest, now.Date, dailyRetentionDays);
                }
                else latest = copies.FirstOrDefault(file => Path.GetFileName(file.Path) == settings.LastLocalFile)
                    ?? copies.FirstOrDefault(file => file.Time <= now.DateTime) ?? copies.FirstOrDefault();
            }
            catch (Exception error) { localError = $"{_backups} · {error.Message}"; }

            // 镜像暂不可用时继续本地备份。重新连接只补最近的一份。
            var updated = settings with
            {
                RetryLocal = localError is not null,
                LastLocalFile = latest == null ? settings.LastLocalFile : Path.GetFileName(latest.Path)
            };
            string? mirrorError = null;
            if (settings.MirrorDirectory is { } mirror)
            {
                try
                {
                    if (!Directory.Exists(mirror)) throw new DirectoryNotFoundException("镜像目录暂不可用。");
                    if (latest is not null)
                    {
                        var name = Path.GetFileName(latest.Path);
                        var target = Path.Combine(mirror, name);
                        var copied = CopyMirror(latest.Path, target);
                        if (copied || name != settings.LastMirrorFile || settings.WaitingSince != null)
                            updated = updated with { LastMirrorFile = name, LastMirrorAt = now, WaitingSince = null };
                    }
                }
                catch (Exception error)
                {
                    mirrorError = error.Message;
                    updated = updated with { WaitingSince = settings.WaitingSince ?? now };
                }
            }
            if (settingsError is null && updated != settings)
            {
                try { Save(updated); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    settingsError = error.Message;
                }
            }
            var overdue = updated.WaitingSince is { } waiting && now - (updated.LastMirrorAt ?? waiting) >= TimeSpan.FromDays(7);
            return new(updated.MirrorDirectory, updated.LastMirrorAt, updated.WaitingSince is not null, overdue, localError, mirrorError)
            {
                SettingsError = settingsError
            };
        }
    }

    private Preferences Load() => File.Exists(_settings)
        ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(_settings)) ?? new(null, null, null, null)
        : new(null, null, null, null);

    private void Save(Preferences value)
    {
        var temporary = _settings + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, _settings, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private BackupFile[] ReadCopies() => Directory.EnumerateFiles(_backups, Prefix + "*.zip")
        .Select(path => (Path: path, Name: Path.GetFileNameWithoutExtension(path)))
        .Where(file => file.Name.Length == Prefix.Length + 18 + 1 + 26 && file.Name[Prefix.Length + 18] == '-' &&
            Ulid.TryParse(file.Name[^26..], out var id) && id.ToString() == file.Name[^26..])
        .Select(file => DateTime.TryParseExact(file.Name.AsSpan(Prefix.Length, 18), TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time) ? new BackupFile(file.Path, time) : null)
        .OfType<BackupFile>().OrderByDescending(file => file.Time).ThenByDescending(file => file.Path, StringComparer.Ordinal).ToArray();

    private static void Prune(BackupFile[] copies, BackupFile latest, DateTime today, int dailyRetentionDays)
    {
        // A busy writing day must not crowd out all earlier daily snapshots.
        var keep = copies.Take(30).Append(latest)
            .Concat(copies.Where(copy => copy.Time.Date >= today.AddDays(1 - dailyRetentionDays)).GroupBy(copy => copy.Time.Date).Select(day => day.First()))
            .Concat(copies.GroupBy(copy => (copy.Time.Year, copy.Time.Month)).Select(month => month.First()))
            .ToHashSet();
        foreach (var copy in copies)
            if (!keep.Contains(copy)) File.Delete(copy.Path);
    }

    private static bool CopyMirror(string source, string target)
    {
        if (File.Exists(target))
        {
            using var left = File.OpenRead(source);
            using var right = File.OpenRead(target);
            if (left.Length == right.Length &&
                System.Security.Cryptography.SHA256.HashData(left).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(right)))
                return false;
            throw new IOException($"镜像目录存在内容不同的同名文件，请先移走该文件再重试。{Path.GetFileName(target)}");
        }
        var temporary = target + "." + EntityIds.New() + ".tmp";
        try
        {
            File.Copy(source, temporary);
            File.Move(temporary, target);
            return true;
        }
        finally { File.Delete(temporary); }
    }
}
