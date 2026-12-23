using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    private const string AttachmentFolder = "attachments";
    private const string PackageDatabase = "data.db";
    private const string PackageManifest = "backup.json";
    private sealed record BackupManifest(int Format, int Schema, Dictionary<string, string> Files);
    private sealed record RestoreJournal(string Previous, bool HadDatabase, bool HadWal, bool HadShm, bool HadAttachments);
    private static string JournalPath(string database) => database + ".restore-pending";
    internal static bool HasInterruptedRestore(string database) => File.Exists(JournalPath(database));

    private static FileStream AcquireLease(string database, bool exclusive)
    {
        // 常规 SQLite 连接共享一个文件锁。恢复申请独占，阻止后台任务重新打开库。
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(database + ".maintenance", FileMode.OpenOrCreate,
                    exclusive ? FileAccess.ReadWrite : FileAccess.Read, exclusive ? FileShare.None : FileShare.Read);
            }
            catch (IOException error)
            {
                if (!exclusive || timer.Elapsed >= TimeSpan.FromSeconds(5))
                    throw new IOException("数据库正在使用或维护中，请稍后重试。", error);
                Thread.Sleep(80);
            }
        }
    }

    private static void RecoverInterruptedRestore(string database)
    {
        if (!File.Exists(JournalPath(database))) return;
        using var lease = AcquireLease(database, exclusive: true);
        if (!File.Exists(JournalPath(database))) return;
        var journal = JsonSerializer.Deserialize<RestoreJournal>(File.ReadAllText(JournalPath(database)))
            ?? throw new InvalidDataException("恢复记录无效。");
        if (!journal.Previous.StartsWith("before-restore-", StringComparison.Ordinal) ||
            journal.Previous != Path.GetFileName(journal.Previous))
            throw new InvalidDataException("恢复记录的旧库位置有误。");
        RollbackRestore(database, journal);
    }

    internal void CreateBackup(string destination)
    {
        if (IsReadOnly) throw new InvalidOperationException("当前库只读，无法创建整库备份。仍可导出正文和开放格式。");
        using var lease = AcquireLease(_path, exclusive: false);
        if (File.Exists(JournalPath(_path))) throw new IOException("上一次恢复尚未完成，请重开应用。");
        CreateBackup(_path, destination);
    }

    private static void CreateBackup(string database, string destination)
    {
        destination = Path.GetFullPath(destination);
        var root = Path.GetDirectoryName(database)!;
        var attachments = Path.Combine(root, AttachmentFolder);
        var name = Path.GetFileName(destination);
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || IsWithin(attachments, destination))
            throw new ArgumentException("备份目标必须是附件目录之外的 ZIP 文件。");
        if (File.Exists(destination)) throw new IOException("同名备份已存在，请选择新文件名。");
        var target = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(target);
        var token = EntityIds.New();
        var snapshot = Path.Combine(target, $".backup-{token}.db");
        var temporary = Path.Combine(target, $".backup-{token}.tmp");
        try
        {
            using (var input = OpenConnection(database, SqliteOpenMode.ReadOnly))
            {
                if (ReadVersion(input, null) != SchemaVersion) throw new InvalidDataException("备份库的版本不受支持。");
                // WAL 写入无需暂停。VACUUM INTO 打开一致快照，目标是自包含的 SQLite 文件。
                Execute(input, null, "VACUUM INTO $file", ("$file", snapshot));
            }
            ValidateBackupDatabase(snapshot, full: false);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    Add(snapshot, PackageDatabase);
                    if (Directory.Exists(attachments))
                    {
                        if ((File.GetAttributes(attachments) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("附件目录不能是链接。");
                        foreach (var file in Directory.EnumerateFiles(attachments, "*",
                                     new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                            Add(file, AttachmentFolder + "/" + Path.GetRelativePath(attachments, file).Replace('\\', '/'));
                    }
                    using var manifest = zip.CreateEntry(PackageManifest).Open();
                    JsonSerializer.Serialize(manifest, new BackupManifest(1, SchemaVersion, hashes));

                    void Add(string path, string entry)
                    {
                        using var input = File.OpenRead(path);
                        hashes.Add(entry, Convert.ToHexString(SHA256.HashData(input)));
                        input.Position = 0;
                        using var content = zip.CreateEntry(entry, CompressionLevel.Optimal).Open();
                        input.CopyTo(content);
                    }
                }
                output.Flush(flushToDisk: true);
            }
            // 同目录原子发布。遇到重名或失败，已有备份不受影响。
            File.Move(temporary, destination);
        }
        finally
        {
            File.Delete(snapshot);
            File.Delete(temporary);
        }
    }

    internal static string RestoreBackup(string database, string archive, Action? afterInstall = null)
    {
        database = Path.GetFullPath(database);
        var root = Path.GetDirectoryName(database)!;
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".restore-" + EntityIds.New());
        Directory.CreateDirectory(staging);
        try
        {
            var candidate = UnpackBackup(archive, staging);
            using var lease = AcquireLease(database, exclusive: true);
            if (File.Exists(JournalPath(database))) throw new IOException("请先重开应用，回滚上次中断的恢复。");
            SqliteConnection.ClearAllPools();
            var previous = "before-restore-" + EntityIds.New();
            if (File.Exists(database))
            {
                VerifyFileHandles(database);
                // 可读的旧库必须完整备份后才能替换。损坏库仍保存原文件及其 WAL。
                if (CanReadPrevious(database))
                {
                    VerifySqliteAccess(database);
                    CreateBackup(database, Path.Combine(root, "backups", previous + ".zip"));
                }
                TryCheckpoint(database);
                VerifyFileHandles(database);
            }

            var attachments = Path.Combine(root, AttachmentFolder);
            if (Directory.Exists(attachments) && (File.GetAttributes(attachments) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("附件目录不能是链接。");
            var journal = new RestoreJournal(previous, File.Exists(database), File.Exists(database + "-wal"),
                File.Exists(database + "-shm"), Directory.Exists(attachments));
            var oldDirectory = Path.Combine(root, previous);
            Directory.CreateDirectory(oldDirectory);
            WriteJournal(database, journal);

            try
            {
                // 始终搬走同一旧库的三件套。残留 WAL 绝不能被重放到新库。
                foreach (var (live, old, original) in RestoreFiles(database, journal))
                    if (original) File.Move(live, old);
                if (journal.HadAttachments) Directory.Move(attachments, Path.Combine(oldDirectory, AttachmentFolder));
                File.Move(candidate, database);
                var extracted = Path.Combine(staging, AttachmentFolder);
                if (Directory.Exists(extracted)) Directory.Move(extracted, attachments);
                afterInstall?.Invoke();
                ValidateBackupDatabase(database, full: true);
                using (var installed = OpenConnection(database, SqliteOpenMode.ReadWrite))
                {
                    if (!string.Equals(Scalar(installed, null, "PRAGMA journal_mode=WAL") as string, "wal", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("恢复库无法启用 WAL。");
                    ReconcileReferences(installed);
                    Execute(installed, null, "PRAGMA wal_checkpoint(TRUNCATE)");
                }
                File.Delete(JournalPath(database));
                return oldDirectory;
            }
            catch (Exception error)
            {
                try { RollbackRestore(database, journal); }
                catch (Exception rollback)
                {
                    throw new IOException($"恢复中断。旧库仍保留在 {oldDirectory}，请重开应用完成回滚。", new AggregateException(error, rollback));
                }
                throw new IOException("恢复失败，已撤回更改并保留原数据库。", error);
            }
        }
        finally { Directory.Delete(staging, recursive: true); }
    }

    private static bool IsWithin(string root, string path) => LocalPathRules.IsWithin(root, path);

    private static void VerifyFileHandles(string database)
    {
        var opened = new List<FileStream>();
        try
        {
            foreach (var path in new[] { database, database + "-wal", database + "-shm" })
                if (File.Exists(path)) opened.Add(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException error)
        {
            throw new IOException("数据库文件仍被占用，请关闭其他正在访问稿件的程序后重试。", error);
        }
        finally { foreach (var stream in opened) stream.Dispose(); }
    }

    private static void VerifySqliteAccess(string database)
    {
        // Unix 的 FileShare 锁不能识别原生 SQLite 连接。使用 SQLite 自身的锁协议
        // 检查存活的连接；维护租约同时阻止 Everleaf 在检查之后重新进入。
        try
        {
            using var connection = OpenConnection(database, SqliteOpenMode.ReadWrite);
            connection.DefaultTimeout = 1;
            if (!string.Equals(Scalar(connection, null, "PRAGMA locking_mode=EXCLUSIVE") as string,
                    "exclusive", StringComparison.OrdinalIgnoreCase))
                throw new IOException("无法确认数据库的独占访问状态。");
            Execute(connection, null, "BEGIN EXCLUSIVE");
            Execute(connection, null, "ROLLBACK");
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
        {
            throw new IOException("数据库仍被 SQLite 连接占用，请关闭其他访问程序后重试。", error);
        }
    }

    private static bool CanReadPrevious(string database)
    {
        try
        {
            using var connection = OpenConnection(database, SqliteOpenMode.ReadOnly);
            var version = ReadVersion(connection, null);
            if (version > SchemaVersion) throw new NotSupportedException("当前库来自较新版本，不能在此版本中恢复。");
            return version == SchemaVersion && (string?)Scalar(connection, null, "PRAGMA quick_check") == "ok";
        }
        catch (InvalidDataException) { return false; }
        catch (SqliteException error) when (error.SqliteErrorCode is 11 or 26) { return false; } // SQLITE_CORRUPT / NOTADB
    }

    private static void TryCheckpoint(string database)
    {
        try
        {
            using var old = OpenConnection(database, SqliteOpenMode.ReadWrite);
            if (ReadVersion(old, null) == SchemaVersion) Execute(old, null, "PRAGMA wal_checkpoint(TRUNCATE)");
        }
        catch (SqliteException) { /* 损坏库或残余 WAL 两者都保留，交由三件套搬运。 */ }
        catch (InvalidDataException) { }
    }

    private static string UnpackBackup(string archive, string staging)
    {
        using var zip = ZipFile.OpenRead(archive);
        var metadata = zip.GetEntry(PackageManifest) ?? throw new InvalidDataException("所选文件不是 Everleaf 整库备份。");
        if (metadata.Length > 16 * 1024 * 1024) throw new InvalidDataException("备份清单过大。");
        using var json = metadata.Open();
        var manifest = JsonSerializer.Deserialize<BackupManifest>(json) ?? throw new InvalidDataException("备份清单无效。");
        if (manifest.Format != 1 || manifest.Schema != SchemaVersion || manifest.Files is null ||
            !manifest.Files.ContainsKey(PackageDatabase))
            throw new InvalidDataException("备份版本不受当前应用支持。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (!seen.Add(name)) throw new InvalidDataException("备份包存在同名条目。");
            if (name == PackageManifest) continue;
            var parts = name.Split('/');
            if (name != PackageDatabase && (parts.Length < 2 || parts[0] != AttachmentFolder ||
                parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                    part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    part.Contains('\\') || part.Contains(':'))))
                throw new InvalidDataException("备份包包含无效路径。");
            if (!manifest.Files.TryGetValue(name, out var expected)) throw new InvalidDataException("备份文件与清单不符。");
            var output = Path.Combine(staging, Path.Combine(parts));
            if (!IsWithin(staging, Path.GetFullPath(output))) throw new InvalidDataException("备份文件路径超出暂存目录。");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            entry.ExtractToFile(output, overwrite: false);
            using var input = File.OpenRead(output);
            if (!string.Equals(expected, Convert.ToHexString(SHA256.HashData(input)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"备份文件校验失败：{name}");
        }
        if (seen.Count != manifest.Files.Count + 1 || !seen.Contains(PackageDatabase))
            throw new InvalidDataException("备份包缺少清单中的文件。");
        var candidate = Path.Combine(staging, PackageDatabase);
        ValidateBackupDatabase(candidate, full: true);
        return candidate;
    }

    private static void ValidateBackupDatabase(string database, bool full)
    {
        using var connection = OpenConnection(database, SqliteOpenMode.ReadOnly);
        if (ReadVersion(connection, null) != SchemaVersion ||
            (string?)Scalar(connection, null, full ? "PRAGMA integrity_check" : "PRAGMA quick_check") != "ok" ||
            Scalar(connection, null, "PRAGMA foreign_key_check") is not null)
            throw new InvalidDataException("备份数据库完整性验证失败。");
        // schema_version 标记不足以证明这是一份完整的 Everleaf 库。
        if (Convert.ToInt32(Scalar(connection, null, """
            SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN
            ('series','docs','blocks','block_versions','versions','ops','daily_stats','snapshots','blobs','blocks_fts')
            """)) != 10) throw new InvalidDataException("备份数据库不包含完整的 Everleaf 表。");
        if (full) _ = Cards(connection, null, null);
    }

    private static void WriteJournal(string database, RestoreJournal journal)
    {
        var pending = JournalPath(database);
        var temporary = pending + "." + EntityIds.New();
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, journal);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, pending);
        }
        finally { File.Delete(temporary); }
    }

    private static IEnumerable<(string Live, string Previous, bool Original)> RestoreFiles(string database, RestoreJournal journal)
    {
        var old = Path.Combine(Path.GetDirectoryName(database)!, journal.Previous, Path.GetFileName(database));
        yield return (database, old, journal.HadDatabase);
        yield return (database + "-wal", old + "-wal", journal.HadWal);
        yield return (database + "-shm", old + "-shm", journal.HadShm);
    }

    private static void RollbackRestore(string database, RestoreJournal journal)
    {
        foreach (var (live, old, original) in RestoreFiles(database, journal))
        {
            if (File.Exists(old)) File.Move(old, live, overwrite: true);
            else if (!original) File.Delete(live);
        }
        var root = Path.GetDirectoryName(database)!;
        var liveAttachments = Path.Combine(root, AttachmentFolder);
        var oldAttachments = Path.Combine(root, journal.Previous, AttachmentFolder);
        if (Directory.Exists(oldAttachments) || !journal.HadAttachments)
        {
            if (Directory.Exists(liveAttachments)) Directory.Delete(liveAttachments, recursive: true);
            if (Directory.Exists(oldAttachments)) Directory.Move(oldAttachments, liveAttachments);
        }
        File.Delete(JournalPath(database));
    }
}
