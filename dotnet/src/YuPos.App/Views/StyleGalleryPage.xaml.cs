using System.Collections.ObjectModel;
using System.Windows.Controls;

namespace YuPos.App.Views;

/// <summary>
/// 样式样张页：把全部控件与状态渲染在一页上。
///
/// <para>
/// <b>为什么需要它</b>：P4 的验收方式是"与旧版逐项对照"。
/// 如果等到 9 个页面都铺完再对照，改样式就要返工 9 个页面；
/// 先出一页样张确认观感，确认之后铺页面才有意义。
/// </para>
///
/// <para>
/// 它同时也是"样式是否覆盖全"的活清单：新增一个控件样式，就往这里加一段。
/// </para>
/// </summary>
public partial class StyleGalleryPage : UserControl
{
    public StyleGalleryPage()
    {
        InitializeComponent();
        SampleRows = BuildSampleRows();
        DataContext = this;
    }

    /// <summary>表格样张的数据（含长菜名与金额，用来看对齐与截断）</summary>
    public ObservableCollection<SampleRow> SampleRows { get; }

    private static ObservableCollection<SampleRow> BuildSampleRows() =>
    [
        new("小炒肉", "热菜", 1, 2800, "已支付"),
        new("蒜蓉小龙虾（大份）", "热菜", 1, 12800, "待支付"),
        new("米饭", "主食", 3, 900, "已支付"),
        new("冰镇啤酒", "酒水", 2, 1200, "已完成"),
        new("老板特调", "临时菜品", 1, 8888, "已取消")
    ];

    /// <summary>表格样张的一行</summary>
    public sealed record SampleRow(string DishName, string Category, int Qty, long AmountCent, string Status);
}
