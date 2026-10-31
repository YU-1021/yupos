namespace YuPos.Tests.Schema;

/// <summary>
/// 结构基准的生成与比对。
///
/// <para>
/// <b>为什么要有基准文件</b>：数据库结构是"看不见的契约"。
/// 少了/多了一列、索引名写错、默认值变了，程序往往还能跑，
/// 但升级路径、历史数据、报表就开始出问题 —— 而且很难当场发现。
/// 所以把"空库迁移后的结构"快照下来纳入版本控制，
/// 任何结构性改动都会让它变化，从而在提交前暴露出来。
/// </para>
///
/// <para>
/// <b>该变了怎么办</b>：确认改动是有意为之，然后跑
/// <code>UPDATE_SCHEMA_BASELINE=1 dotnet test</code>
/// 重新生成基准，并把基准文件的 diff 一起提交
/// （diff 本身就是"结构改了什么"的评审材料）。
/// </para>
/// </summary>
internal static class SchemaBaseline
{
    /// <summary>是否处于"更新基准"模式</summary>
    public static bool IsUpdating =>
        string.Equals(
            Environment.GetEnvironmentVariable("UPDATE_SCHEMA_BASELINE"),
            "1",
            StringComparison.Ordinal);

    /// <summary>
    /// 比对快照与基准；处于更新模式时改为写入基准。
    /// </summary>
    /// <returns>更新模式下返回 true（表示"已写入、跳过比对"）</returns>
    public static bool Verify(string actualSnapshot)
    {
        if (IsUpdating)
        {
            FixturePaths.WriteExpectedSchema(actualSnapshot);
            return true;
        }

        var expected = FixturePaths.ReadExpectedSchemaLines();
        var actual = FixturePaths.SplitLines(actualSnapshot);

        AssertSnapshotEquals(expected, actual);
        return false;
    }

    /// <summary>
    /// 逐行比对，失败时指出第一处差异的上下文。
    /// </summary>
    /// <remarks>
    /// 不用 <c>Assert.Equal(数组)</c>：那样失败信息只给两个大数组，
    /// 看不出"到底哪张表、哪一列变了"。这里手工找第一处差异并给出前后几行。
    /// </remarks>
    public static void AssertSnapshotEquals(string[] expected, string[] actual)
    {
        var max = Math.Max(expected.Length, actual.Length);

        for (var i = 0; i < max; i++)
        {
            var e = i < expected.Length ? expected[i] : "(缺失)";
            var a = i < actual.Length ? actual[i] : "(缺失)";

            if (string.Equals(e, a, StringComparison.Ordinal))
            {
                continue;
            }

            var from = Math.Max(0, i - 4);
            var context = string.Join(
                "\n",
                Enumerable.Range(from, Math.Min(9, max - from))
                    .Select(n =>
                    {
                        var le = n < expected.Length ? expected[n] : "(缺失)";
                        var la = n < actual.Length ? actual[n] : "(缺失)";
                        return le == la ? $"    {n + 1,4}  = {le}" : $"  → {n + 1,4}  基准: {le}\n         实际: {la}";
                    }));

            Assert.Fail(
                $"数据库结构与基准不一致（第 {i + 1} 行）：\n" +
                $"  基准: {e}\n" +
                $"  实际: {a}\n\n" +
                $"上下文：\n{context}\n\n" +
                "若这是**有意的**结构改动，请跑 UPDATE_SCHEMA_BASELINE=1 dotnet test 更新基准，\n" +
                "并把基准文件的 diff 一起提交；若不是，说明改动意外影响了结构。");
        }
    }
}
