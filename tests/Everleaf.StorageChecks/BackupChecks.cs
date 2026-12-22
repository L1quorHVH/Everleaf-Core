using System.Diagnostics;
using System.IO.Compression;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Everleaf.Core.Storage;
using Microsoft.Data.Sqlite;

internal static class BackupChecks
{
    internal static async Task RunAsync(string directory)
    {
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            count++;
        }

        var root = Path.Combine(directory, "restore-target");
        var database = Path.Combine(root, "data.db");
        var source = new ManuscriptService(database);
        var first = source.CreateBook("备份时的作品", null);
        var initial = source.AddBlock(first.DocumentId, first.ChapterId, "a1", new(BlockKind.Paragraph, BlockBody.FromText("备份时的正文")));
        source.CreateNamedVersion(first.DocumentId, "手写版本");
        var attachments = Path.Combine(root, "attachments");
        Directory.CreateDirectory(Path.Combine(attachments, "引用"));
        File.WriteAllText(Path.Combine(attachments, "引用", "参考资料.txt"), "备份时的附件");
        var package = Path.Combine(directory, "library-backup.zip");
        using (var writer = Open(database))
        {
            Sql(writer, "UPDATE docs SET title='备份时的作品（来自 WAL）'");
            Check(new FileInfo(database + "-wal").Length > 0, "构造未检查点的已提交 WAL");
            source.CreateBackup(package);
            using var zip = ZipFile.OpenRead(package);
            Check(zip.GetEntry("data.db") is not null && zip.GetEntry("data.db-wal") is null &&
                zip.GetEntry("attachments/引用/参考资料.txt") is not null, "快照导出单库文件和附件");
            try { ManuscriptService.RestoreBackup(database, package); throw new InvalidOperationException("库被占用时应中止恢复"); }
            catch (IOException) { count++; }
        }
        try { source.CreateBackup(package); throw new InvalidOperationException("备份不可覆盖"); }
        catch (IOException) { count++; }

        using (var worker = await StartWorker("--backup-wal-worker", database))
        {
            try { ManuscriptService.RestoreBackup(database, package); throw new InvalidOperationException("跨进程占用时应中止恢复"); }
            catch (IOException) { count++; }
            Check(!worker.HasExited && source.ReadShelf().Books.Single().Title == "恢复前的作品（来自残留 WAL）",
                "拒绝恢复后保留外部进程和已提交内容");
            worker.Kill();
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        File.WriteAllText(Path.Combine(attachments, "引用", "参考资料.txt"), "恢复前的附件");
        Check(File.Exists(database + "-wal") && new FileInfo(database + "-wal").Length > 0, "强制终止留下真实 WAL");
        try
        {
            ManuscriptStore.RestoreBackup(database, package, () => throw new IOException("模拟新库安装后的磁盘故障"));
            throw new InvalidOperationException("应回滚故障");
        }
        catch (IOException error) when (error.Message.Contains("已撤回更改"))
        {
            Check(source.ReadShelf().Books.Single().Title == "恢复前的作品（来自残留 WAL）" &&
                File.ReadAllText(Path.Combine(attachments, "引用", "参考资料.txt")) == "恢复前的附件",
                "失败回滚保留 WAL 中的提交和旧附件");
        }

        using (var worker = await StartWorker("--backup-restore-worker", database, package))
        {
            worker.Kill();
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        Check(File.Exists(database + ".restore-pending"), "安装阶段进程终止留下恢复记录");
        var reopened = new ManuscriptService(database);
        Check(!File.Exists(database + ".restore-pending") && reopened.ReadShelf().Books.Single().Title == "恢复前的作品（来自残留 WAL）" &&
            File.ReadAllText(Path.Combine(attachments, "引用", "参考资料.txt")) == "恢复前的附件", "重启自动撤回中断的恢复");

        var retained = ManuscriptService.RestoreBackup(database, package);
        var restored = new ManuscriptService(database);
        Check(restored.ReadShelf().Books.Single().Title == "备份时的作品（来自 WAL）" &&
            restored.OpenChapter(first.DocumentId, first.ChapterId).Content.Text == "备份时的正文" &&
            restored.ReadAt(first.DocumentId, initial.Sequence).Any(block => block.Id == initial.Id), "备份包含当时 WAL、正文和历史");
        Check(restored.ReadVersions(first.DocumentId).Single().Label == "手写版本" &&
            File.ReadAllText(Path.Combine(attachments, "引用", "参考资料.txt")) == "备份时的附件", "还原命名版本和配套附件");
        Check(new ManuscriptService(Path.Combine(retained, "data.db")).ReadShelf().Books.Single().Title == "恢复前的作品（来自残留 WAL）" &&
            Directory.EnumerateFiles(Path.Combine(root, "backups"), "before-restore-*.zip").Any(), "恢复前的整库 ZIP 和旧库三件套目录都保留");

        var blankTarget = Path.Combine(directory, "other-place", "data.db");
        ManuscriptService.RestoreBackup(blankTarget, package);
        Check(new ManuscriptService(blankTarget).ReadShelf().Books.Single().Id == first.DocumentId, "可恢复到独立空目录");

        var broken = Path.Combine(directory, "damaged-backup.zip");
        File.Copy(package, broken);
        using (var zip = ZipFile.Open(broken, ZipArchiveMode.Update))
        {
            zip.GetEntry("data.db")!.Delete();
            using var output = new StreamWriter(zip.CreateEntry("data.db").Open());
            output.WriteLine("损坏快照");
        }
        try { ManuscriptService.RestoreBackup(database, broken); throw new InvalidOperationException("损坏的备份必须拒绝"); }
        catch (InvalidDataException)
        {
            Check(source.ReadShelf().Books.Single().Title == "备份时的作品（来自 WAL）", "校验失败不触碰原稿");
        }
        using (var current = Open(database)) Sql(current, "UPDATE meta SET value='3' WHERE key='schema_version'");
        try { new ManuscriptService(database).CreateBackup(Path.Combine(directory, "future.zip")); throw new Exception("只读禁止备份"); }
        catch (InvalidOperationException) { count++; }
        try { ManuscriptService.RestoreBackup(database, package); throw new Exception("较新库禁止恢复"); }
        catch (NotSupportedException) { count++; }

        var autoRoot = Path.Combine(directory, "auto-backup");
        var auto = new AutomaticBackups(autoRoot);
        var working = new ManuscriptService(Path.Combine(autoRoot, "data.db"));
        working.OpenFirstChapter();
        var local = Path.Combine(autoRoot, "backups");
        var mirror = Path.Combine(directory, "mirror");
        Directory.CreateDirectory(mirror);
        var day = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.FromHours(8));
        Check(auto.Run(working, day).MirrorDirectory is null && Directory.GetFiles(local, "*.zip").Length == 1, "每日首次启动有本地备份");
        auto.Run(working, day.AddHours(1));
        Check(Directory.GetFiles(local, "*.zip").Length == 1, "同一天重复启动不重复创建");
        auto.SetMirror(mirror);
        var connected = auto.Run(working, day.AddHours(2), atExit: true);
        Check(Directory.GetFiles(local, "*.zip").Length == 2 && Directory.GetFiles(mirror, "*.zip").Length == 1 &&
            connected.LastMirror == day.AddHours(2), "退出新备份，镜像仅同步最近一份");
        Directory.Move(mirror, mirror + "-offline");
        var disconnected = auto.Run(working, day.AddDays(8));
        Check(disconnected.WaitingForMirror && disconnected.MirrorOverdue && disconnected.LocalError is null,
            "离线镜像已超过七天，仍创建本地备份");
        Directory.Move(mirror + "-offline", mirror);
        var reconnected = auto.Run(working, day.AddDays(9));
        Check(!reconnected.WaitingForMirror && reconnected.LastMirror == day.AddDays(9) &&
            Directory.GetFiles(mirror, "*.zip").Length == 2, "恢复访问时只补最近备份");

        var manual = Path.Combine(local, "Everleaf-手动-备用.zip");
        File.Copy(package, manual);
        var lookalike = Path.Combine(local, "Everleaf-auto-20261001-070000000-" + new string('x', 26) + ".zip");
        File.Copy(package, lookalike);
        var older = Path.Combine(local, $"Everleaf-auto-20261001-080000000-{EntityIds.New()}.zip");
        File.Copy(package, older);
        for (var i = 0; i < 35; i++)
            File.Copy(package, Path.Combine(local, $"Everleaf-auto-20261115-0800{i:D2}000-{EntityIds.New()}.zip"));
        auto.Run(working, day.AddDays(30));
        Check(File.Exists(lookalike), "不清理仅名称长度相同的外部 ZIP");
        Check(Directory.GetFiles(local, "Everleaf-auto-*.zip").Length == 34 && File.Exists(manual) && File.Exists(older) &&
            Directory.EnumerateFiles(local, "Everleaf-auto-20261109-*.zip").Any() &&
            Directory.EnumerateFiles(local, "Everleaf-auto-20261110-*.zip").Any() &&
            !Directory.EnumerateFiles(local, "Everleaf-auto-20261101-*.zip").Any(),
            "当天密集备份仍保留近 30 天每日代表、较早月份代表和手动备份");

        auto.Run(working, day.AddDays(30), atExit: true, dailyRetentionDays: 7);
        Check(!Directory.EnumerateFiles(local, "Everleaf-auto-20261109-*.zip").Any() && File.Exists(manual) && File.Exists(older),
            "缩短每日快照周期仍保留手动与月份备份");
        var settings = Path.Combine(autoRoot, "backup-settings.json");
        var originalSettings = File.ReadAllText(settings);
        File.WriteAllText(settings, "{坏掉的设置");
        var invalidSettings = auto.Run(working, day.AddDays(31));
        Check(invalidSettings.SettingsError is not null && invalidSettings.LocalError is null &&
            Directory.EnumerateFiles(local, "Everleaf-auto-20261202-*.zip").Any() &&
            File.ReadAllText(settings) == "{坏掉的设置", "镜像设置损坏时仍应完成本机备份并保留原设置");
        File.WriteAllText(settings, originalSettings);

        var settingsTemp = settings + ".tmp";
        Directory.CreateDirectory(settingsTemp);
        var blockedSettings = auto.Run(working, day.AddDays(32));
        Check(blockedSettings.SettingsError is not null && blockedSettings.LocalError is null &&
            Directory.EnumerateFiles(local, "Everleaf-auto-20261203-*.zip").Any() &&
            File.ReadAllText(settings) == originalSettings, "镜像状态写不进设置时不应把已完成的本机备份报成失败");
        Directory.Delete(settingsTemp);

        Directory.Move(local, local + "-unavailable");
        File.WriteAllText(local, "占用备份目录路径");
        var unavailable = auto.Run(working, day.AddDays(33));
        Check(unavailable.LocalError is not null && unavailable.SettingsError is null, "备份路径不可用时应报告本机错误");
        File.Delete(local);
        Directory.Move(local + "-unavailable", local);
        var retried = auto.Run(working, day.AddDays(33));
        Check(retried.LocalError is null && Directory.EnumerateFiles(local, "Everleaf-auto-20261204-*.zip").Any(),
            "路径恢复后重试并生成本机备份");

        var clockRoot = Path.Combine(directory, "clock-rollback");
        var clockMirror = Directory.CreateDirectory(Path.Combine(directory, "clock-mirror")).FullName;
        var clockService = new ManuscriptService(Path.Combine(clockRoot, "data.db"));
        var clock = new AutomaticBackups(clockRoot);
        clock.SetMirror(clockMirror);
        clockService.CreateBook("校时前", null);
        clock.Run(clockService, day.AddDays(90));
        clockService.CreateBook("校时后", null);
        clock.Run(clockService, day, atExit: true);
        var fresh = Directory.GetFiles(clockMirror, "Everleaf-auto-20261101-*.zip");
        Check(fresh.Length == 1, "时间回拨仍镜像刚生成的快照");
        var verify = Path.Combine(directory, "clock-verify", "data.db");
        ManuscriptService.RestoreBackup(verify, fresh.Single());
        Check(new ManuscriptService(verify).ReadShelf().Books.Any(b => b.Title == "校时后"), "镜像可恢复校时后的新稿");
        File.WriteAllText(fresh.Single(), "截断");
        var conflict = new AutomaticBackups(clockRoot).Run(clockService, day.AddMinutes(15));
        Check(conflict.WaitingForMirror && conflict.MirrorError != null && File.ReadAllText(fresh.Single()) == "截断",
            "重新启动后仍检查最新镜像，发现同名损坏文件时提示且不覆盖");
        File.Delete(fresh.Single());
        Check(!clock.Run(clockService, day.AddMinutes(30)).WaitingForMirror && File.Exists(fresh.Single()), "移走损坏镜像后自动补齐");

        if (OperatingSystem.IsLinux())
        {
            var caseRoot = Path.Combine(directory, "case-sensitive");
            var data = Path.Combine(caseRoot, "data");
            var externalMirror = Path.Combine(caseRoot, "DATA");
            Directory.CreateDirectory(externalMirror);
            var caseService = new ManuscriptService(Path.Combine(data, "data.db"));
            caseService.CreateBook("大小写路径", null);
            Directory.CreateDirectory(Path.Combine(data, "attachments"));
            var alternate = Path.Combine(data, "ATTACHMENTS", "outside-attachments.zip");
            caseService.CreateBackup(alternate);
            Check(File.Exists(alternate), "Linux 大小写不同的目录不能被当作同一附件目录");
            var caseBackups = new AutomaticBackups(data);
            caseBackups.SetMirror(externalMirror);
            var copied = caseBackups.Run(caseService, day);
            Check(copied.MirrorError is null && Directory.GetFiles(externalMirror, "*.zip").Length == 1,
                "Linux data 与 DATA 是不同目录，允许作为外部镜像");
        }
        Console.WriteLine($"PASS: {count} backup and rollback checks");
    }

    internal static void RunWorker(string mode, string database, string? archive)
    {
        static void Wait()
        {
            Console.WriteLine("ready");
            Console.ReadLine();
        }
        if (mode == "--backup-wal-worker")
        {
            using var connection = Open(database);
            Sql(connection, "PRAGMA wal_autocheckpoint=0");
            Sql(connection, "UPDATE docs SET title='恢复前的作品（来自残留 WAL）'");
            Wait();
        }
        else ManuscriptStore.RestoreBackup(database, archive!, Wait);
    }

    private static async Task<Process> StartWorker(string mode, params string[] args)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("未找到测试进程。");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(BackupChecks).Assembly.Location);
        start.ArgumentList.Add(mode);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var worker = Process.Start(start) ?? throw new InvalidOperationException("无法启动测试进程。");
        try
        {
            if (await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)) != "ready")
                throw new InvalidOperationException("检查进程没有到达预定步骤。");
            return worker;
        }
        catch
        {
            if (!worker.HasExited) worker.Kill();
            worker.Dispose();
            throw;
        }
    }

    private static SqliteConnection Open(string database)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Sql(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
