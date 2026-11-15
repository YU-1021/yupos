using System.Globalization;

namespace YuPos.Domain.Runtime;

/// <summary>
/// 营业日口径：**凌晨 5 点之前算前一天**。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不能按自然日算</b>：大排档的夜宵做到一两点是常态。
/// 按自然日分，01:30 那一桌会被算进"第二天"—— 收银员凌晨结账时看到的
/// "今天营业额"里只有那一桌，而前一天看到的是全部堂食，两边都不对；
/// 单号也会在凌晨 0 点突然从 0001 重来，而那时店还没打烊。
/// </para>
/// <para>
/// <b>为什么切点做成参数而不是写死常量</b>：店主说 5 点，但真到夏天可能改成 6 点；
/// 值放在 <c>app-config.json</c> 的 <c>bizDayCutHour</c>，不用改代码。
/// </para>
/// <para>
/// 只影响"哪一天"这个归属：库里的时间戳仍然记真实时刻（小票上要打真实时间）。
/// </para>
/// </remarks>
public static class BizCalendar
{
    /// <summary>默认切点：凌晨 5 点之前的单算前一天</summary>
    public const int DefaultCutHour = 5;

    /// <summary>把切点收敛到合法范围（0~23）；越界回落默认值</summary>
    public static int NormalizeCutHour(int cutHour) => cutHour is >= 0 and <= 23 ? cutHour : DefaultCutHour;

    /// <summary>
    /// 这一刻属于哪个营业日的**起点时刻**。
    /// </summary>
    /// <remarks>
    /// 05:00 之后 → 当天 00:00；05:00 之前 → 前一天 00:00。
    /// 返回的是"营业日对应的日期 00:00"，配上 <see cref="QueryRange"/> 才能变成查询区间。
    /// </remarks>
    public static DateTime BizDayStart(DateTime value, int cutHour = DefaultCutHour)
    {
        var hour = NormalizeCutHour(cutHour);
        var day = value.Date;

        return value.Hour < hour ? day.AddDays(-1) : day;
    }

    /// <summary>营业日（yyyy-MM-dd），用于单号流水与按天汇总</summary>
    public static string ToBizDate(DateTime value, int cutHour = DefaultCutHour) =>
        BizDayStart(value, cutHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>营业日的紧凑形式（yyyyMMdd），用于单号</summary>
    public static string ToCompactDate(DateTime value, int cutHour = DefaultCutHour) =>
        BizDayStart(value, cutHour).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>
    /// 一个营业日覆盖的**查询区间**：<c>[当天 cutHour, 次日 cutHour)</c>。
    /// </summary>
    /// <param name="bizDay">营业日（用 <see cref="BizDayStart"/> 得到的那一天）</param>
    /// <param name="cutHour">切点小时</param>
    /// <remarks>
    /// 报表与订单查询必须用这个区间，而不是 <c>00:00~23:59</c> ——
    /// 否则凌晨那几单要么被算进第二天，要么两天都不算（最糟：账目凭空少一段）。
    /// 返回的 <c>To</c> 是**开区间**（不含），拼库文本时用 <c>23:59:59</c> 收口。
    /// </remarks>
    public static (DateTime From, DateTime To) QueryRange(
        DateTime bizDay,
        int cutHour = DefaultCutHour)
    {
        var hour = NormalizeCutHour(cutHour);
        var from = bizDay.Date.AddHours(hour);

        return (from, from.AddDays(1));
    }

    /// <summary>营业日起止的库文本（含首含尾，便于直接拼 SQL 的 BETWEEN）</summary>
    public static (string From, string To) QueryRangeText(
        DateTime bizDay,
        int cutHour = DefaultCutHour)
    {
        var (from, to) = QueryRange(bizDay, cutHour);

        return (AppTime.ToDbText(from), AppTime.ToDbText(to.AddSeconds(-1)));
    }
}
