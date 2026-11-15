using System.IO;
using YuPos.App.Diagnostics;

namespace YuPos.App.Tests;

/// <summary>
/// 单实例锁（<see cref="SingleInstance"/>）。
/// </summary>
/// <remarks>
/// <para>
/// 它守的是一件很具体的事：两个程序同开一个库时，
/// <b>单号分配是"读 order_seq → 加 1 → 写回"</b>，两边会读到同一个值。
/// 好在 <c>order_no</c> 有 UNIQUE 约束，撞了会报错而不是静默重复 ——
/// 但"点了开单却弹报错"在收银台上就是事故，所以要在入口就挡住。
/// </para>
/// <para>
/// 锁按<b>数据库文件</b>分：同一台电脑放两个店（两个库）是合理用法，不该互相挡。
/// </para>
/// </remarks>
public class SingleInstanceTests
{
    private static string NewDbPath(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "si-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    [Fact]
    public void 第一个实例拿到锁()
    {
        var db = NewDbPath("a.db");

        using var first = SingleInstance.Acquire(db);

        Assert.True(first.IsFirst);
    }

    /// <summary>
    /// 锁名必须带 <c>Global\</c> 前缀。
    /// </summary>
    /// <remarks>
    /// 不带前缀的命名对象属于**当前登录会话**：快速用户切换或远程桌面下，
    /// "另一个会话"看不到它 —— 两个人各开一个实例同时写同一份库，
    /// 单号重复、界面各改各的，正是这把锁要防的事。
    /// 反向验证点：把前缀删掉，本用例必红。
    /// </remarks>
    [Fact]
    public void 锁名必须跨会话全局可见()
    {
        var name = SingleInstance.MutexNameFor(NewDbPath("a.db"));

        Assert.StartsWith(@"Global\", name, StringComparison.Ordinal);
    }

    [Fact]
    public void 第二个实例拿不到锁()
    {
        var db = NewDbPath("a.db");

        using var first = SingleInstance.Acquire(db);
        using var second = SingleInstance.Acquire(db);

        Assert.True(first.IsFirst);
        Assert.False(second.IsFirst);
    }

    /// <summary>不同数据库互不影响 —— 一台机器放两个店是合理用法。</summary>
    [Fact]
    public void 不同数据库的锁互不影响()
    {
        using var shopA = SingleInstance.Acquire(NewDbPath("a.db"));
        using var shopB = SingleInstance.Acquire(NewDbPath("b.db"));

        Assert.True(shopA.IsFirst);
        Assert.True(shopB.IsFirst);
    }

    /// <summary>上一个实例退出（释放锁）之后，下一个能正常拿到。</summary>
    [Fact]
    public void 释放后可以重新拿到()
    {
        var db = NewDbPath("a.db");

        using (var first = SingleInstance.Acquire(db))
        {
            Assert.True(first.IsFirst);
        }

        using var again = SingleInstance.Acquire(db);

        Assert.True(again.IsFirst);
    }

    /// <summary>
    /// 取锁失败不能连累收银：路径给得再离谱也只是"放行"。
    /// </summary>
    /// <remarks>
    /// 宁可偶发地允许重复开，也不要因为锁的毛病让人打不开收银 ——
    /// 打不开收银是立刻的损失，重复开是概率风险。
    /// </remarks>
    [Fact]
    public void 路径异常时不抛异常()
    {
        var ex = Record.Exception(() =>
        {
            using var instance = SingleInstance.Acquire("   ");
        });

        Assert.Null(ex);
    }
}
