using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace YuPos.App.Diagnostics;

/// <summary>
/// 单实例锁：同一台机器、同一个数据库，只允许一个程序在跑。
///
/// <para><b>为什么必须有</b>（不是"多此一举的洁癖"）：</para>
/// <list type="bullet">
///   <item><b>单号会撞</b>：单号分配是"读 order_seq → 加 1 → 写回"。
///     两个实例同时开单时都读到同一个值，就会写同一个号。
///     好在 <c>order_no</c> 有 UNIQUE 约束，撞了会报错而不是静默重复 ——
///     但收银台上"点了开单却弹出报错"就是事故。</item>
///   <item><b>序号会跳</b>：没有唯一冲突也会出现"单号 5、7、8"这种跳号，
///     对账时解释不清。</item>
///   <item><b>两台界面各改各的</b>：一边退菜、一边收款，
///     最后谁对谁错说不清 —— 而 SQLite 允许多连接写，不会有任何提示。</item>
/// </list>
///
/// <para>
/// <b>锁按数据库文件分</b>，不是按整台机器：同一台电脑上放两个店
/// （两个库文件）是合理用法，不该互相挡住。
/// </para>
///
/// <para>
/// 用 <c>createdNew</c> 判断而不是 <c>WaitOne</c>：
/// Mutex 对同一线程是<b>可重入</b>的，同一个进程再取一次也会成功，
/// 那样就测不出"已经有一个在跑"。
/// </para>
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex? _mutex;

    private SingleInstance(Mutex? mutex, bool isFirst)
    {
        _mutex = mutex;
        IsFirst = isFirst;
    }

    /// <summary>本进程是不是第一个（拿到锁的）</summary>
    public bool IsFirst { get; }

    /// <summary>
    /// 尝试取锁。
    /// </summary>
    /// <param name="databaseFile">数据库文件路径（锁按它分，不同库互不影响）</param>
    /// <remarks>
    /// <b>取锁本身绝不抛异常</b>：抢不到锁只是"别开了"，
    /// 不该让程序起不来 —— 真有异常时按"自己是第一个"放行，
    /// 宁可偶发地允许重复开，也不要因为锁的毛病让人打不开收银。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "锁出问题不能连累收银：抢不到锁只是'别开了'，不该让程序起不来。")]
    public static SingleInstance Acquire(string databaseFile)
    {
        try
        {
            var name = NameFor(databaseFile);
            var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);

            return new SingleInstance(mutex, createdNew);
        }
        catch
        {
            // 见注释：锁出问题不能连累收银，按"放行"处理
            return new SingleInstance(null, isFirst: true);
        }
    }

    /// <summary>
    /// 按数据库路径生成锁名。
    /// </summary>
    /// <remarks>
    /// 用哈希而不是原始路径：锁名里不允许出现反斜杠（会当成命名空间分隔符），
    /// 而且路径里的店名会泄漏到系统对象名里。
    /// <para>
    /// <b>必须带 <c>Global\</c> 前缀</b>：不带前缀的命名对象属于**当前登录会话**，
    /// 快速用户切换或远程桌面下"另一个会话"看不到它 —— 两个人各开一个实例，
    /// 同时写同一份库（单号重复、两边各改各的，正是单实例锁要防的事）。
    /// </para>
    /// </remarks>
    private static string NameFor(string databaseFile) => MutexNameFor(databaseFile);

    /// <summary>
    /// 按数据库路径生成锁名（内部可见，便于用例断言它带 <c>Global\</c>）。
    /// </summary>
    internal static string MutexNameFor(string databaseFile)
    {
        var normalized = Path.GetFullPath(databaseFile).ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));

        // 取前 8 字节够用了：锁名只要在"同一台机器的若干个库"之间不撞即可
        var tag = Convert.ToHexString(hash, 0, 8);

        return $"Global\\yupos-single-{tag}";
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "释放失败无所谓：进程退出时内核会回收。")]
    public void Dispose()
    {
        try
        {
            if (_mutex is not null)
            {
                if (IsFirst)
                {
                    _mutex.ReleaseMutex();
                }

                _mutex.Dispose();
            }
        }
        catch
        {
            // 释放失败无所谓：进程退出时内核会回收
        }
    }
}
