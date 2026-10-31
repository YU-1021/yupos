using System.Globalization;

namespace YuPos.Domain.Runtime;

/// <summary>
/// 时间文本的统一口径。
///
/// <para>
/// <b>库里所有时间都是本地时间的 <c>yyyy-MM-dd HH:mm:ss</c> 文本</b>，
/// 与旧版完全一致。不存 UTC、不存时间戳整数 ——
/// 小票上要给客人看时间，报表要按"营业日"分组，
/// 而"营业日"是店主理解的本地日，不是 UTC 日。
/// 换成 UTC 会让"凌晨 1 点那单算哪天"变成一个新问题。
/// </para>
///
/// <para>
/// <b>为什么不直接用 <c>DateTime.Now</c></b>：测试不能依赖当前日期
/// （今天跑和明天跑结果不同），所以调用方通过 <c>Func&lt;DateTime&gt;</c> 注入时间，
/// 生产传 <see cref="Now"/>，测试传固定值。
/// </para>
/// </summary>
public static class AppTime
{
    /// <summary>数据库文本格式</summary>
    public const string DbFormat = "yyyy-MM-dd HH:mm:ss";

    /// <summary>当前本地时间（生产默认）</summary>
    public static DateTime Now => DateTime.Now;

    /// <summary>转成库里的时间文本</summary>
    /// <remarks>
    /// 必须固定区域性：某些区域下会得到不同的日历或分隔符，
    /// 而库里存的是能被字符串比较排序的固定格式（报表按它做范围查询）。
    /// </remarks>
    public static string ToDbText(DateTime value) =>
        value.ToString(DbFormat, CultureInfo.InvariantCulture);

    /// <summary>营业日（yyyy-MM-dd），用于单号流水与按天汇总</summary>
    public static string ToBizDate(DateTime value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>营业日的紧凑形式（yyyyMMdd），用于单号</summary>
    public static string ToCompactDate(DateTime value) =>
        value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}
