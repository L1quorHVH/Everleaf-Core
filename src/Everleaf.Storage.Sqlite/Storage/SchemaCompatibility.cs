using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    private static void ValidateReadableSchema(SqliteConnection connection, int schema)
    {
        var declared = Scalar(connection, null, "SELECT value FROM meta WHERE key='minimum_reader_version'") as string;
        if (declared is not null)
        {
            if (!int.TryParse(declared, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minimum) || minimum < 1)
                throw new InvalidDataException("最低读取版本标记无效。");
            if (minimum > SchemaVersion) throw new NotSupportedException($"此数据库需要读取能力 {minimum}，当前支持 {SchemaVersion}。");
        }
        // 只读预编译查询，不建表、不执行迁移。较新版本不能只凭版本号就假定布局可读。
        string[] probes =
        [
            "SELECT id,name,ord,created_at,updated_at,deleted_at FROM series LIMIT 0",
            "SELECT id,series_id,ord,title,created_at,updated_at,deleted_at,meta_json FROM docs LIMIT 0",
            "SELECT id,doc_id,parent_id,ord,kind,body,format,body_hash,plain,summary,beats_json,attrs_json,state,word_count,char_count,created_at,updated_at,deleted_at FROM blocks LIMIT 0",
            "SELECT block_id,doc_id,seq,parent_id,ord,kind,body_hash,summary,beats_json,attrs_json,state,deleted_at,ts FROM block_versions LIMIT 0",
            "SELECT seq,doc_id,ts,kind,block_id,payload FROM ops LIMIT 0",
            "SELECT id,doc_id,created_at,seq,label,auto,word_count,delta_words,note FROM versions LIMIT 0",
            "SELECT hash,zdata,raw_len,ref_count,created_at FROM blobs LIMIT 0",
            "SELECT doc_id,date,start_count,end_count,updated_at FROM daily_stats LIMIT 0",
            "SELECT plain,summary FROM blocks_fts LIMIT 0"
        ];
        try
        {
            foreach (var sql in probes)
            {
                using var command = Command(connection, null, sql);
                using var reader = command.ExecuteReader();
            }
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 1)
        {
            if (schema > SchemaVersion) throw new NotSupportedException("较新数据库的结构不能安全读取，请升级核心。", error);
            throw new InvalidDataException("数据库缺少当前格式所需的结构。", error);
        }
    }
}
