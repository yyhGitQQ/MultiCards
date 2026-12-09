using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using MultiCards.Models;

namespace MultiCards.Data;

/// <summary>
/// 单文件 SQLite 工程库。整个工程（节点、连线、附件 BLOB）都在这一个 .db 文件里，
/// 复制 db 文件即可迁移工程。
/// </summary>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection _connection;

    public string FilePath { get; }
    public long ProjectId { get; private set; }
    public string ProjectName { get; private set; } = "";

    private Database(string path, SqliteConnection connection)
    {
        FilePath = path;
        _connection = connection;
    }

    #region 打开 / 创建 / 备份

    public static Database Open(string path)
    {
        path = Path.GetFullPath(path);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();

        Execute(conn, "PRAGMA journal_mode=WAL;");
        Execute(conn, "PRAGMA foreign_keys=OFF;");
        Execute(conn, "PRAGMA synchronous=NORMAL;");
        CreateSchema(conn);
        MigrateLegacyLinkForeignKey(conn);
        EnsureStyleColumns(conn);
        Execute(conn, "PRAGMA foreign_keys=ON;");

        var db = new Database(path, conn);
        db.EnsureProject();
        return db;
    }

    public static Database Create(string path)
    {
        path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var f = path + suffix;
            if (File.Exists(f)) File.Delete(f);
        }
        return Open(path);
    }

    private static void CreateSchema(SqliteConnection conn)
    {
        Execute(conn, """
            CREATE TABLE IF NOT EXISTS project (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP,
                updated_at TEXT DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS graph_node (
                id TEXT PRIMARY KEY,
                project_id INTEGER NOT NULL,
                x REAL NOT NULL DEFAULT 0,
                y REAL NOT NULL DEFAULT 0,
                width REAL NOT NULL DEFAULT 320,
                height REAL NOT NULL DEFAULT 240,
                title TEXT,
                node_type TEXT NOT NULL,
                url TEXT,
                content TEXT,
                is_collapsed INTEGER DEFAULT 0,
                FOREIGN KEY(project_id) REFERENCES project(id)
            );

            CREATE TABLE IF NOT EXISTS graph_link (
                id TEXT PRIMARY KEY,
                project_id INTEGER NOT NULL,
                source_node_id TEXT NOT NULL,
                source_anchor TEXT NOT NULL,
                target_node_id TEXT NOT NULL,
                target_anchor TEXT NOT NULL,
                FOREIGN KEY(project_id) REFERENCES project(id)
            );

            CREATE TABLE IF NOT EXISTS node_attachment (
                id TEXT PRIMARY KEY,
                node_id TEXT NOT NULL,
                name TEXT NOT NULL,
                mime_type TEXT,
                size INTEGER NOT NULL DEFAULT 0,
                data BLOB NOT NULL,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP,
                FOREIGN KEY(node_id) REFERENCES graph_node(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_node_project ON graph_node(project_id);
            CREATE INDEX IF NOT EXISTS idx_link_project ON graph_link(project_id);
            CREATE INDEX IF NOT EXISTS idx_attach_node ON node_attachment(node_id);

            CREATE TABLE IF NOT EXISTS project_asset (
                project_id INTEGER NOT NULL,
                kind TEXT NOT NULL,
                name TEXT,
                mime_type TEXT,
                size INTEGER NOT NULL DEFAULT 0,
                data BLOB NOT NULL,
                updated_at TEXT DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (project_id, kind)
            );
            """);
    }

    /// <summary>
    /// 需求文档里的 DDL 把 graph_link.project_id 外键误指向了 graph_node(id)，
    /// 打开旧库时把这张表重建为指向 project(id)，避免保存连线时报外键错误。
    /// </summary>
    private static void MigrateLegacyLinkForeignKey(SqliteConnection conn)
    {
        var wrong = false;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_list(graph_link);";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.FieldCount > 2 && !reader.IsDBNull(2) &&
                    string.Equals(reader.GetString(2), "graph_node", StringComparison.OrdinalIgnoreCase))
                {
                    wrong = true;
                }
            }
        }

        if (!wrong) return;

        Execute(conn, """
            ALTER TABLE graph_link RENAME TO graph_link_legacy;
            CREATE TABLE graph_link (
                id TEXT PRIMARY KEY,
                project_id INTEGER NOT NULL,
                source_node_id TEXT NOT NULL,
                source_anchor TEXT NOT NULL,
                target_node_id TEXT NOT NULL,
                target_anchor TEXT NOT NULL,
                FOREIGN KEY(project_id) REFERENCES project(id)
            );
            INSERT INTO graph_link (id, project_id, source_node_id, source_anchor, target_node_id, target_anchor)
                SELECT id, project_id, source_node_id, source_anchor, target_node_id, target_anchor FROM graph_link_legacy;
            DROP TABLE graph_link_legacy;
            CREATE INDEX IF NOT EXISTS idx_link_project ON graph_link(project_id);
            """);
    }

    /// <summary>
    /// 节点样式（字体 / 字色 / 背景图）与工程皮肤是后加的能力，
    /// 对已存在的旧库用 ALTER TABLE 补齐列，数据无损。
    /// </summary>
    private static void EnsureStyleColumns(SqliteConnection conn)
    {
        EnsureColumn(conn, "graph_node", "font_family", "TEXT");
        EnsureColumn(conn, "graph_node", "font_size", "REAL");
        EnsureColumn(conn, "graph_node", "font_color", "TEXT");
        EnsureColumn(conn, "graph_node", "bg_attachment_id", "TEXT");
        EnsureColumn(conn, "graph_node", "bg_overlay", "REAL DEFAULT 0.35");
        EnsureColumn(conn, "graph_node", "bg_color", "TEXT");
        EnsureColumn(conn, "graph_node", "title_font_family", "TEXT");
        EnsureColumn(conn, "graph_node", "title_font_size", "REAL");
        EnsureColumn(conn, "graph_node", "title_color", "TEXT");
        EnsureColumn(conn, "graph_node", "children_collapsed", "INTEGER DEFAULT 0");
        EnsureColumn(conn, "project", "skin", "TEXT");
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA table_info({table});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.FieldCount > 1 && !reader.IsDBNull(1) &&
                    string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    return;
            }
        }

        Execute(conn, $"ALTER TABLE {table} ADD COLUMN {column} {definition};");
    }

    private void EnsureProject()
    {
        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name FROM project ORDER BY id LIMIT 1;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                ProjectId = reader.GetInt64(0);
                ProjectName = reader.GetString(1);
                return;
            }
        }

        var name = Path.GetFileNameWithoutExtension(FilePath);
        ProjectName = string.IsNullOrWhiteSpace(name) ? "未命名工程" : name;

        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO project (name) VALUES ($name); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$name", ProjectName);
            ProjectId = (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    public void RenameProject(string name)
    {
        ProjectName = name;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE project SET name=$n, updated_at=CURRENT_TIMESTAMP WHERE id=$id;";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$id", ProjectId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>把当前库整体备份到目标路径（用于“另存为”）。</summary>
    public void BackupTo(string targetPath)
    {
        targetPath = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var f = targetPath + suffix;
            if (File.Exists(f)) File.Delete(f);
        }

        var csb = new SqliteConnectionStringBuilder { DataSource = targetPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false };
        using var dest = new SqliteConnection(csb.ToString());
        dest.Open();
        _connection.BackupDatabase(dest);
    }

    #endregion

    #region 节点

    public List<GraphNode> LoadNodes()
    {
        var list = new List<GraphNode>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, project_id, x, y, width, height, title, node_type, url, content, is_collapsed,
                   font_family, font_size, font_color, bg_attachment_id, bg_overlay, bg_color,
                   title_font_family, title_font_size, title_color, children_collapsed
            FROM graph_node WHERE project_id=$p ORDER BY rowid;
            """;
        cmd.Parameters.AddWithValue("$p", ProjectId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new GraphNode
            {
                Id = r.GetString(0),
                ProjectId = r.GetInt64(1),
                X = r.GetDouble(2),
                Y = r.GetDouble(3),
                Width = r.GetDouble(4),
                Height = r.GetDouble(5),
                Title = r.IsDBNull(6) ? "" : r.GetString(6),
                NodeKind = ParseKind(r.GetString(7)),
                Url = r.IsDBNull(8) ? null : r.GetString(8),
                Content = r.IsDBNull(9) ? "" : r.GetString(9),
                IsCollapsed = !r.IsDBNull(10) && r.GetInt64(10) != 0,
                FontFamily = r.IsDBNull(11) ? null : r.GetString(11),
                FontSize = r.IsDBNull(12) ? null : r.GetDouble(12),
                FontColor = r.IsDBNull(13) ? null : r.GetString(13),
                BackgroundAttachmentId = r.IsDBNull(14) ? null : r.GetString(14),
                BackgroundOverlay = r.IsDBNull(15) ? 0.35 : r.GetDouble(15),
                BackgroundColor = r.IsDBNull(16) ? null : r.GetString(16),
                TitleFontFamily = r.IsDBNull(17) ? null : r.GetString(17),
                TitleFontSize = r.IsDBNull(18) ? null : r.GetDouble(18),
                TitleColor = r.IsDBNull(19) ? null : r.GetString(19),
                IsChildrenCollapsed = !r.IsDBNull(20) && r.GetInt64(20) != 0
            });
        }
        return list;
    }

    private static NodeKind ParseKind(string value) => value switch
    {
        "web" => NodeKind.Web,
        "markdown" => NodeKind.Markdown,
        _ => NodeKind.Text
    };

    public static string KindToDb(NodeKind kind) => kind switch
    {
        NodeKind.Web => "web",
        NodeKind.Markdown => "markdown",
        _ => "text"
    };

    public void SaveGraph(IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphLink> links)
    {
        using var tx = _connection.BeginTransaction();

        foreach (var node in nodes) UpsertNodeCore(node, tx);
        foreach (var link in links) UpsertLinkCore(link, tx);

        var nodeIds = new HashSet<string>(nodes.Select(n => n.Id), StringComparer.Ordinal);
        var linkIds = new HashSet<string>(links.Select(l => l.Id), StringComparer.Ordinal);

        var existingLinks = new List<string>();
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id FROM graph_link WHERE project_id=$p;";
            cmd.Parameters.AddWithValue("$p", ProjectId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) existingLinks.Add(r.GetString(0));
        }
        foreach (var id in existingLinks.Where(id => !linkIds.Contains(id))) DeleteLinkCore(id, tx);

        var existingNodes = new List<string>();
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id FROM graph_node WHERE project_id=$p;";
            cmd.Parameters.AddWithValue("$p", ProjectId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) existingNodes.Add(r.GetString(0));
        }
        foreach (var id in existingNodes.Where(id => !nodeIds.Contains(id))) DeleteNodeCore(id, tx);

        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE project SET updated_at=CURRENT_TIMESTAMP WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", ProjectId);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void UpsertNode(GraphNode node)
    {
        using var tx = _connection.BeginTransaction();
        UpsertNodeCore(node, tx);
        tx.Commit();
    }

    private void UpsertNodeCore(GraphNode n, SqliteTransaction tx)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO graph_node (id, project_id, x, y, width, height, title, node_type, url, content, is_collapsed,
                                    font_family, font_size, font_color, bg_attachment_id, bg_overlay, bg_color,
                                    title_font_family, title_font_size, title_color, children_collapsed)
            VALUES ($id, $pid, $x, $y, $w, $h, $title, $type, $url, $content, $collapsed,
                    $font, $fontSize, $fontColor, $bg, $overlay, $bgColor,
                    $tfont, $tfontSize, $tcolor, $childrenCollapsed)
            ON CONFLICT(id) DO UPDATE SET
                project_id=excluded.project_id,
                x=excluded.x, y=excluded.y,
                width=excluded.width, height=excluded.height,
                title=excluded.title, node_type=excluded.node_type,
                url=excluded.url, content=excluded.content,
                is_collapsed=excluded.is_collapsed,
                font_family=excluded.font_family, font_size=excluded.font_size,
                font_color=excluded.font_color, bg_attachment_id=excluded.bg_attachment_id,
                bg_overlay=excluded.bg_overlay, bg_color=excluded.bg_color,
                title_font_family=excluded.title_font_family, title_font_size=excluded.title_font_size,
                title_color=excluded.title_color, children_collapsed=excluded.children_collapsed;
            """;
        cmd.Parameters.AddWithValue("$id", n.Id);
        cmd.Parameters.AddWithValue("$pid", n.ProjectId == 0 ? ProjectId : n.ProjectId);
        cmd.Parameters.AddWithValue("$x", n.X);
        cmd.Parameters.AddWithValue("$y", n.Y);
        cmd.Parameters.AddWithValue("$w", n.Width);
        cmd.Parameters.AddWithValue("$h", n.Height);
        cmd.Parameters.AddWithValue("$title", (object?)n.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$type", KindToDb(n.NodeKind));
        cmd.Parameters.AddWithValue("$url", (object?)n.Url ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$content", (object?)n.Content ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$collapsed", n.IsCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$font", (object?)n.FontFamily ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fontSize", (object?)n.FontSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fontColor", (object?)n.FontColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bg", (object?)n.BackgroundAttachmentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$overlay", n.BackgroundOverlay);
        cmd.Parameters.AddWithValue("$bgColor", (object?)n.BackgroundColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tfont", (object?)n.TitleFontFamily ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tfontSize", (object?)n.TitleFontSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tcolor", (object?)n.TitleColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$childrenCollapsed", n.IsChildrenCollapsed ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>只更新样式字段（字体、字色、背景图、背景色、遮罩）。</summary>
    public void UpdateNodeStyle(GraphNode n)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE graph_node SET font_family=$font, font_size=$fontSize, font_color=$fontColor,
                                  bg_attachment_id=$bg, bg_overlay=$overlay, bg_color=$bgColor,
                                  title_font_family=$tfont, title_font_size=$tfontSize, title_color=$tcolor
            WHERE id=$id;
            """;
        cmd.Parameters.AddWithValue("$font", (object?)n.FontFamily ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fontSize", (object?)n.FontSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fontColor", (object?)n.FontColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bg", (object?)n.BackgroundAttachmentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bgColor", (object?)n.BackgroundColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$overlay", n.BackgroundOverlay);
        cmd.Parameters.AddWithValue("$tfont", (object?)n.TitleFontFamily ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tfontSize", (object?)n.TitleFontSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tcolor", (object?)n.TitleColor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", n.Id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>只更新「子卡片是否收起」。</summary>
    public void UpdateNodeChildrenCollapsed(string nodeId, bool collapsed)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET children_collapsed=$c WHERE id=$id;";
        cmd.Parameters.AddWithValue("$c", collapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", nodeId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>读取工程保存的皮肤 id（旧库没有则返回 null）。</summary>
    public string? LoadSkin()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT skin FROM project WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", ProjectId);
        var value = cmd.ExecuteScalar();
        return value == null || value == DBNull.Value ? null : (string)value;
    }

    public void SaveSkin(string skinId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE project SET skin=$s, updated_at=CURRENT_TIMESTAMP WHERE id=$id;";
        cmd.Parameters.AddWithValue("$s", skinId);
        cmd.Parameters.AddWithValue("$id", ProjectId);
        cmd.ExecuteNonQuery();
    }

    public void UpdateNodeGeometry(GraphNode n)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET x=$x, y=$y, width=$w, height=$h, is_collapsed=$c WHERE id=$id;";
        cmd.Parameters.AddWithValue("$x", n.X);
        cmd.Parameters.AddWithValue("$y", n.Y);
        cmd.Parameters.AddWithValue("$w", n.Width);
        cmd.Parameters.AddWithValue("$h", n.Height);
        cmd.Parameters.AddWithValue("$c", n.IsCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", n.Id);
        cmd.ExecuteNonQuery();
    }

    public void UpdateNodeContent(string nodeId, string? content)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET content=$c WHERE id=$id;";
        cmd.Parameters.AddWithValue("$c", (object?)content ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", nodeId);
        cmd.ExecuteNonQuery();
    }

    public void UpdateNodeTitle(string nodeId, string? title)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET title=$t WHERE id=$id;";
        cmd.Parameters.AddWithValue("$t", (object?)title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", nodeId);
        cmd.ExecuteNonQuery();
    }

    public void UpdateNodeUrl(string nodeId, string? url)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET url=$u WHERE id=$id;";
        cmd.Parameters.AddWithValue("$u", (object?)url ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", nodeId);
        cmd.ExecuteNonQuery();
    }

    public void UpdateNodeCollapsed(string nodeId, bool collapsed)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "UPDATE graph_node SET is_collapsed=$c WHERE id=$id;";
        cmd.Parameters.AddWithValue("$c", collapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", nodeId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteNode(string nodeId)
    {
        using var tx = _connection.BeginTransaction();
        DeleteNodeCore(nodeId, tx);
        tx.Commit();
    }

    private void DeleteNodeCore(string nodeId, SqliteTransaction tx)
    {
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM graph_link WHERE source_node_id=$id OR target_node_id=$id;";
            cmd.Parameters.AddWithValue("$id", nodeId);
            cmd.ExecuteNonQuery();
        }
        // 显式删除附件，避免外键未开启时残留（表本身也配置了 ON DELETE CASCADE）
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM node_attachment WHERE node_id=$id;";
            cmd.Parameters.AddWithValue("$id", nodeId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM graph_node WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", nodeId);
            cmd.ExecuteNonQuery();
        }
    }

    #endregion

    #region 连线

    public List<GraphLink> LoadLinks()
    {
        var list = new List<GraphLink>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, project_id, source_node_id, source_anchor, target_node_id, target_anchor
            FROM graph_link WHERE project_id=$p ORDER BY rowid;
            """;
        cmd.Parameters.AddWithValue("$p", ProjectId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new GraphLink
            {
                Id = r.GetString(0),
                ProjectId = r.GetInt64(1),
                SourceNodeId = r.GetString(2),
                SourceAnchor = r.GetString(3),
                TargetNodeId = r.GetString(4),
                TargetAnchor = r.GetString(5)
            });
        return list;
    }

    public void UpsertLink(GraphLink link)
    {
        using var tx = _connection.BeginTransaction();
        UpsertLinkCore(link, tx);
        tx.Commit();
    }

    private void UpsertLinkCore(GraphLink l, SqliteTransaction tx)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO graph_link (id, project_id, source_node_id, source_anchor, target_node_id, target_anchor)
            VALUES ($id, $pid, $src, $sa, $dst, $ta)
            ON CONFLICT(id) DO UPDATE SET
                source_node_id=excluded.source_node_id, source_anchor=excluded.source_anchor,
                target_node_id=excluded.target_node_id, target_anchor=excluded.target_anchor;
            """;
        cmd.Parameters.AddWithValue("$id", l.Id);
        cmd.Parameters.AddWithValue("$pid", l.ProjectId == 0 ? ProjectId : l.ProjectId);
        cmd.Parameters.AddWithValue("$src", l.SourceNodeId);
        cmd.Parameters.AddWithValue("$sa", l.SourceAnchor);
        cmd.Parameters.AddWithValue("$dst", l.TargetNodeId);
        cmd.Parameters.AddWithValue("$ta", l.TargetAnchor);
        cmd.ExecuteNonQuery();
    }

    public void DeleteLink(string linkId)
    {
        using var tx = _connection.BeginTransaction();
        DeleteLinkCore(linkId, tx);
        tx.Commit();
    }

    private void DeleteLinkCore(string linkId, SqliteTransaction tx)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM graph_link WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", linkId);
        cmd.ExecuteNonQuery();
    }

    #endregion

    #region 附件

    /// <summary>只读取附件元信息，不加载 BLOB。</summary>
    public List<NodeAttachment> LoadAttachmentMeta(string nodeId)
    {
        var list = new List<NodeAttachment>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, node_id, name, mime_type, size, created_at FROM node_attachment WHERE node_id=$n ORDER BY created_at, rowid;";
        cmd.Parameters.AddWithValue("$n", nodeId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new NodeAttachment
            {
                Id = r.GetString(0),
                NodeId = r.GetString(1),
                Name = r.GetString(2),
                MimeType = r.IsDBNull(3) ? null : r.GetString(3),
                Size = r.IsDBNull(4) ? 0 : r.GetInt64(4),
                Data = null,
                CreatedAt = r.IsDBNull(5) ? null : r.GetString(5)
            });
        return list;
    }

    /// <summary>
    /// 懒加载附件二进制。ownerNodeId 必须与附件所属节点一致，
    /// 这是 attachment:// 协议“禁止跨节点读取”的最后一道闸门。
    /// </summary>
    public (byte[] Data, string? Mime)? LoadAttachmentData(string attachmentId, string ownerNodeId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT data, mime_type FROM node_attachment WHERE id=$id AND node_id=$owner;";
        cmd.Parameters.AddWithValue("$id", attachmentId);
        cmd.Parameters.AddWithValue("$owner", ownerNodeId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var data = r.IsDBNull(0) ? Array.Empty<byte>() : (byte[])r[0];
        var mime = r.IsDBNull(1) ? null : r.GetString(1);
        return (data, mime);
    }

    public void InsertAttachment(NodeAttachment attachment)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO node_attachment (id, node_id, name, mime_type, size, data)
            VALUES ($id, $node, $name, $mime, $size, $data);
            """;
        cmd.Parameters.AddWithValue("$id", attachment.Id);
        cmd.Parameters.AddWithValue("$node", attachment.NodeId);
        cmd.Parameters.AddWithValue("$name", attachment.Name);
        cmd.Parameters.AddWithValue("$mime", (object?)attachment.MimeType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", attachment.Size);
        cmd.Parameters.AddWithValue("$data", attachment.Data ?? Array.Empty<byte>());
        cmd.ExecuteNonQuery();
    }

    public void DeleteAttachment(string attachmentId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM node_attachment WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", attachmentId);
        cmd.ExecuteNonQuery();
    }

    #endregion

    #region 工程级资源（画布背景图等）

    /// <summary>工程级二进制资源一次性存进 db，保证「一个 db 就是整个工程」。</summary>
    public void SaveProjectAsset(string kind, string? name, string? mime, byte[] data)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project_asset (project_id, kind, name, mime_type, size, data, updated_at)
            VALUES ($p, $k, $name, $mime, $size, $data, CURRENT_TIMESTAMP)
            ON CONFLICT(project_id, kind) DO UPDATE SET
                name=excluded.name, mime_type=excluded.mime_type,
                size=excluded.size, data=excluded.data, updated_at=CURRENT_TIMESTAMP;
            """;
        cmd.Parameters.AddWithValue("$p", ProjectId);
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$mime", (object?)mime ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$size", data.Length);
        cmd.Parameters.AddWithValue("$data", data);
        cmd.ExecuteNonQuery();
    }

    public (byte[] Data, string? Name, string? Mime)? LoadProjectAsset(string kind)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT data, name, mime_type FROM project_asset WHERE project_id=$p AND kind=$k;";
        cmd.Parameters.AddWithValue("$p", ProjectId);
        cmd.Parameters.AddWithValue("$k", kind);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var data = r.IsDBNull(0) ? Array.Empty<byte>() : (byte[])r[0];
        var name = r.IsDBNull(1) ? null : r.GetString(1);
        var mime = r.IsDBNull(2) ? null : r.GetString(2);
        return (data, name, mime);
    }

    public string? LoadProjectAssetName(string kind)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM project_asset WHERE project_id=$p AND kind=$k;";
        cmd.Parameters.AddWithValue("$p", ProjectId);
        cmd.Parameters.AddWithValue("$k", kind);
        var value = cmd.ExecuteScalar();
        return value == null || value == DBNull.Value ? null : (string)value;
    }

    public void DeleteProjectAsset(string kind)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM project_asset WHERE project_id=$p AND kind=$k;";
        cmd.Parameters.AddWithValue("$p", ProjectId);
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.ExecuteNonQuery();
    }

    #endregion

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        try
        {
            Execute(_connection, "PRAGMA wal_checkpoint(TRUNCATE);");
        }
        catch
        {
            // 忽略：关闭阶段不阻塞
        }
        _connection.Dispose();
    }
}