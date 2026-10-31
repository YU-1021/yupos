namespace YuPos.Data.Sqlite;

/// <summary>
/// 一次结构迁移。
/// </summary>
/// <param name="Version">目标版本号，写进 <c>PRAGMA user_version</c></param>
/// <param name="Name">可读名称，出现在启动日志里</param>
/// <param name="Sql">要执行的 DDL/DML（可含多条语句）</param>
/// <remarks>
/// <para>
/// 迁移在<b>一个事务</b>里执行，执行成功才把 <c>user_version</c> 提升到
/// <see cref="Version"/>。所以"中途失败"不会留下一个半升级的库 ——
/// 要么完整升上去，要么原样退回。
/// </para>
/// <para>
/// SQL 必须写死：SQLite 会把 <c>CREATE TABLE</c> 的原始文本存进
/// <c>sqlite_master</c>，动态拼出来的语句会让结构快照比对误报"漂移"。
/// </para>
/// </remarks>
public readonly record struct Migration(int Version, string Name, string Sql);
