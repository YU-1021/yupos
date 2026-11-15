namespace YuPos.Data.Diagnostics;

/// <summary>
/// 数据层的告警（读库时发现的脏数据）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么需要它</b>：有些问题不该让整次读取失败（比如某一行的 <c>qty</c> 被手工写成了
/// <c>'abc'</c>），但**更不能静默按 0 算钱** —— 那样错得很安静。
/// 折中做法：按默认值继续读，同时把这件事记下来，在自检面板上露出来。
/// </para>
/// <para>
/// 只在内存里、进程内：它描述的是"这次运行读到了什么脏数据"，不是审计日志。
/// 同一条消息只记一次，最多留 50 条，避免一次翻页刷出几千条把界面拖死。
/// </para>
/// </remarks>
public static class DataWarnings
{
    private const int MaxItems = 50;

    private static readonly Lock Gate = new();

    private static readonly List<string> Items = [];

    /// <summary>已记录的告警（快照）</summary>
    public static IReadOnlyList<string> All
    {
        get
        {
            lock (Gate)
            {
                return [.. Items];
            }
        }
    }

    /// <summary>记一条（重复的、超出上限的都忽略）</summary>
    public static void Add(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (Gate)
        {
            if (Items.Count >= MaxItems || Items.Contains(message, StringComparer.Ordinal))
            {
                return;
            }

            Items.Add(message);
        }
    }

    /// <summary>清空（测试与"重新自检"用）</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Items.Clear();
        }
    }
}
