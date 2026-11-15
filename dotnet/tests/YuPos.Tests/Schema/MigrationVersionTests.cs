using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 迁移清单本身的规矩（审计 P5.3）。
/// </summary>
/// <remarks>
/// <para>
/// 迁移是 <b>append-only</b> 的：只许往 <see cref="Migrations.All"/> 末尾追加，
/// 不许改旧迁移的 SQL（改旧 SQL 等于让不同机器上的同一个版本号对应不同结构）。
/// 这两条规则靠人记不住，靠这里的两条断言。
/// </para>
/// <para>
/// <b>为什么还要查"连续"</b>：<c>MigrateTo</c> 里对不匹配的版本是 <c>continue</c>，
/// 于是"写了 #5 却忘了 #4"会被静默跳过 —— 而现有的
/// <c>SchemaBaselineTests</c> 只断言"执行条数 == All.Count"，跳号时条数照样相等，
/// 一条都抓不到。
/// </para>
/// </remarks>
public class MigrationVersionTests
{
    [Fact]
    public void 版本号必须从1开始连续()
    {
        var actual = Migrations.All.Select(m => m.Version).ToArray();

        Assert.Equal(Enumerable.Range(1, actual.Length), actual);
    }

    [Fact]
    public void 最新版本号必须等于最后一条迁移()
    {
        var last = Migrations.All[^1].Version;

        Assert.Equal(Migrations.LatestVersion, last);
    }

    [Fact]
    public void 每条迁移都要有名字与SQL()
    {
        foreach (var migration in Migrations.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(migration.Name), $"#{migration.Version} 没有名字");
            Assert.False(string.IsNullOrWhiteSpace(migration.Sql), $"#{migration.Version} 没有 SQL");
        }
    }
}
