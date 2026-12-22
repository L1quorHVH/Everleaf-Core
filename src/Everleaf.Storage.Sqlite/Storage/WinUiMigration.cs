using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

/// <summary>Read only the user's selected WinUI files. SQLite housekeeping always runs against a private copy.</summary>
public sealed class WinUiMigration : IDisposable
{
    private readonly DirectoryInfo staging;
    private readonly string sourceRoot;
    public LibraryShelf Shelf { get; }
    public int AttachmentCount { get; }
    private WinUiMigration(DirectoryInfo directory, string root, LibraryShelf shelf, int count) =>
        (staging, sourceRoot, Shelf, AttachmentCount) = (directory, root, shelf, count);

    public static WinUiMigration Inspect(string database)
    {
        database = Path.GetFullPath(database);
        var root = Path.GetDirectoryName(database)!;
        if (!File.Exists(database) || File.Exists(database + ".restore-pending") || File.Exists(database + "-journal"))
            throw new IOException("请先在旧版完成稿库恢复并正常退出，再选择 data.db。");
        var leasePath = Path.Combine(root, "session.lock");
        using var lease = File.Exists(leasePath) ? new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var stage = Directory.CreateTempSubdirectory("Everleaf-migrate-");
        try
        {
            var copy = Path.Combine(stage.FullName, "data.db");
            var wal = database + "-wal";
            var dbTime = File.GetLastWriteTimeUtc(database);
            var logTime = File.GetLastWriteTimeUtc(wal);
            static void Copy(string source, string destination)
            {
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new IOException("迁移不支持文件链接。");
                using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.CopyTo(output);
            }
            Copy(database, copy);
            if (File.Exists(wal)) Copy(wal, copy + "-wal");
            var shelf = ManuscriptStore.InspectLegacyCopy(copy);
            int count = 0;
            void Attachments(string from, string to)
            {
                if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0) throw new IOException("附件目录包含链接，请检查后重试。");
                Directory.CreateDirectory(to);
                foreach (var file in Directory.EnumerateFiles(from)) { Copy(file, Path.Combine(to, Path.GetFileName(file))); count++; }
                foreach (var directory in Directory.EnumerateDirectories(from)) Attachments(directory, Path.Combine(to, Path.GetFileName(directory)));
            }
            var attachments = Path.Combine(root, "attachments");
            if (Directory.Exists(attachments)) Attachments(attachments, Path.Combine(stage.FullName, "attachments"));
            if (dbTime != File.GetLastWriteTimeUtc(database) || logTime != File.GetLastWriteTimeUtc(wal))
                throw new IOException("检查中旧稿库发生了变化，请退出旧版再试。");
            return new(stage, root, shelf, count);
        }
        catch { stage.Delete(true); throw; }
    }

    public string SaveCopy(string parent)
    {
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("请选择已存在的目标目录。");
        if (LocalPathRules.IsWithin(sourceRoot, parent))
            throw new IOException("请选择旧稿库目录之外的位置，避免副本混入原库或附件。");
        var token = Guid.NewGuid().ToString("N");
        var temp = Path.Combine(Path.GetFullPath(parent), ".everleaf-import-" + token);
        var final = Path.Combine(Path.GetFullPath(parent), "Everleaf-WinUI-" + token);
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var file in Directory.EnumerateFiles(staging.FullName, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(temp, Path.GetRelativePath(staging.FullName, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, false);
            }
            var verified = ManuscriptStore.InspectLegacyCopy(Path.Combine(temp, "data.db"));
            if (!Shelf.Books.SequenceEqual(verified.Books)) throw new InvalidDataException("副本书目核验失败。");
            File.WriteAllText(Path.Combine(temp, "everleaf-migrated.txt"), "Everleaf · WinUI 稿库副本");
            Directory.Move(temp, final);
            return final;
        }
        catch { if (Directory.Exists(temp)) Directory.Delete(temp, true); throw; }
    }

    public void Dispose() { if (staging.Exists) staging.Delete(true); }
}

internal sealed partial class ManuscriptStore
{
    internal static LibraryShelf InspectLegacyCopy(string path)
    {
        using (var connection = OpenConnection(path, SqliteOpenMode.ReadOnly))
        {
            var schema = ReadVersion(connection, null);
            if (schema != SchemaVersion) throw new NotSupportedException($"旧库格式为 {schema}，当前仅支持 WinUI 格式 {SchemaVersion}。");
            ValidateReadableSchema(connection, schema);
        }
        ValidateBackupDatabase(path, full: true);
        var store = new ManuscriptStore(path);
        var shelf = store.ReadShelf();
        foreach (var book in shelf.Books)
        {
            var blocks = store.ReadCurrent(book.Id, false);
            if (blocks.Count(b => b.Kind == BlockKind.Chapter) != book.ChapterCount ||
                blocks.Where(b => b.Kind.CountsAsBody()).Sum(b => (long)b.Body.WordCount) != book.Words)
                throw new InvalidDataException("旧库字数或章节数不一致。");
            foreach (var block in blocks)
                if (BlockBody.Parse(block.Body.Json).Evaluate() != block.Body) throw new InvalidDataException("稿件正文校验失败。");
        }
        return shelf;
    }
}
