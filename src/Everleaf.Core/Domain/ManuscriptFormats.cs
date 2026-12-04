namespace Everleaf.Core.Domain;

/// <summary>当前实现支持的持久化格式；程序集版本不替代数据格式版本。</summary>
public static class ManuscriptFormats
{
    public const int DatabaseSchema = 2;
    public const int Body = 1;
    public const int Attributes = 1;
    public const int BackupArchive = 1;
}
