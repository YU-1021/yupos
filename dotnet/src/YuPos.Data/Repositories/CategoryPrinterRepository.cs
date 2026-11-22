using Microsoft.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 分类 → 出品口 的绑定。
///
/// <para>
/// <b>为什么要单独写一个仓储</b>：这张表是复合主键（分类 + 打印机），
/// 通用仓储的 <c>Delete(key)</c> 只能按 <c>category_id</c> 删 ——
/// 那会把该分类的<b>所有</b>绑定一起删掉，
/// 而"取消其中一台"是常见操作。所以精确解绑必须自己写。
/// </para>
///
/// <para>
/// 外键是 <c>ON DELETE CASCADE</c>：删分类或删打印机时数据库会自动清掉相关行。
/// 这里仍提供显式解绑，是为了在"一次只解一台"这种数据库管不到的场景下也能精确操作。
/// </para>
///
/// <para>
/// <b>⚠ 运行期唯一的调用方是 <see cref="YuPos.Data.Files.MenuFile.FromDatabase"/></b>
/// （把 v2 旧库里的绑定导成 <c>menu.json</c>）。v3 起分类绑定已经住在菜单文件里，
/// 运行期读写绑定请走 <c>MenuCatalog.CategoryPrinters</c>／<c>MenuService</c>。
/// 这里<b>不在</b> <see cref="Repositories"/> 集合里 —— 加进去就等于给
/// "读同一件事"开出第二条路，两边打架时没人查得出来。
/// </para>
/// </summary>
public sealed class CategoryPrinterRepository
{
    private readonly SqliteConnection _connection;

    public CategoryPrinterRepository(SqliteConnection connection) =>
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>全部绑定</summary>
    public IReadOnlyList<CategoryPrinter> All() =>
        Query("SELECT category_id, printer_id FROM category_printer;", null);

    /// <summary>某分类绑定的出品口 id</summary>
    public IReadOnlyList<long> PrinterIdsOf(long categoryId) =>
        [.. Query(
            "SELECT category_id, printer_id FROM category_printer WHERE category_id = $id;",
            command => command.Parameters.AddWithValue("$id", categoryId))
            .Select(link => link.PrinterId)];

    /// <summary>绑定了某台打印机的分类 id</summary>
    public IReadOnlyList<long> CategoryIdsOf(long printerId) =>
        [.. Query(
            "SELECT category_id, printer_id FROM category_printer WHERE printer_id = $id;",
            command => command.Parameters.AddWithValue("$id", printerId))
            .Select(link => link.CategoryId)];

    /// <summary>建立绑定（已存在则什么都不做）。返回是否新插入。</summary>
    public bool Bind(long categoryId, long printerId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText =
            """
            INSERT OR IGNORE INTO category_printer (category_id, printer_id)
            VALUES ($category, $printer);
            """;
        command.Parameters.AddWithValue("$category", categoryId);
        command.Parameters.AddWithValue("$printer", printerId);

        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>解除一台打印机与一个分类的绑定。返回是否真的删掉了。</summary>
    public bool Unbind(long categoryId, long printerId) =>
        Execute(
            "DELETE FROM category_printer WHERE category_id = $category AND printer_id = $printer;",
            command =>
            {
                command.Parameters.AddWithValue("$category", categoryId);
                command.Parameters.AddWithValue("$printer", printerId);
            }) > 0;

    /// <summary>清掉某台打印机的全部绑定（删打印机时用）</summary>
    public int UnbindPrintersAll(long printerId) =>
        Execute(
            "DELETE FROM category_printer WHERE printer_id = $printer;",
            command => command.Parameters.AddWithValue("$printer", printerId));

    // ─────────────────────────── 内部 ───────────────────────────

    private List<CategoryPrinter> Query(string sql, Action<SqliteCommand>? bind)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);

        using var reader = command.ExecuteReader();
        var rows = new List<CategoryPrinter>();

        while (reader.Read())
        {
            rows.Add(new CategoryPrinter
            {
                CategoryId = reader.GetInt64(0),
                PrinterId = reader.GetInt64(1)
            });
        }

        return rows;
    }

    private int Execute(string sql, Action<SqliteCommand>? bind)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        return command.ExecuteNonQuery();
    }
}
