using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using YuPos.Domain.Runtime;

namespace YuPos.App.Input;

/// <summary>
/// 只在"焦点不在输入框里"时才执行的命令包装。
/// </summary>
/// <remarks>
/// <para>
/// WPF 的 <see cref="KeyBinding"/> 挂在窗口上，<b>不管焦点在哪都会触发</b>。
/// 于是收银员在「临时菜品」名称框里打字、顺手按 F9（想回主菜单看桌台）时，
/// <c>Navigate</c> 会新建页面，把整份购物车（`DraftCart`）连同页面一起丢掉 ——
/// 已经点的五道菜凭空消失，没有任何提示。
/// </para>
/// <para>
/// 这里判断 <see cref="Keyboard.FocusedElement"/> 是不是文本输入控件，
/// 是就不执行（也不吞掉按键：让文本框自己处理 F9 之外的东西）。
/// </para>
/// </remarks>
internal sealed class FocusAwareCommand(ICommand inner) : ICommand
{
    private readonly ICommand _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public event EventHandler? CanExecuteChanged
    {
        add => _inner.CanExecuteChanged += value;
        remove => _inner.CanExecuteChanged -= value;
    }

    /// <summary>焦点是否落在"用户正在输入"的控件里</summary>
    public static bool IsTextInputFocused =>
        Keyboard.FocusedElement is TextBoxBase;

    public bool CanExecute(object? parameter) =>
        !IsTextInputFocused && _inner.CanExecute(parameter);

    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        _inner.Execute(parameter);
    }
}

/// <summary>
/// 把 <see cref="AppShortcuts"/> 的表变成真正生效的 WPF 键绑定。
///
/// <para>
/// 分工：快捷键表在领域层（可单测、无 WPF 依赖），这个类只负责"接上"。
/// 这样改键位不需要动界面代码，也不会因为改键位弄坏别的逻辑。
/// </para>
///
/// <para>
/// 未注册命令的动作会被**跳过而不是报错**：不同页面能做的事不一样
/// （点单页没有"现金收款"），全局绑定不该因为某个页面缺命令就崩。
/// </para>
/// </summary>
public sealed class ShortcutRouter
{
    private readonly Dictionary<string, ICommand> _commands = new(StringComparer.Ordinal);
    private readonly List<string> _skipped = [];

    /// <summary>为某个动作注册命令；重复注册覆盖前者</summary>
    public ShortcutRouter Register(string action, ICommand? command)
    {
        if (command is not null)
        {
            _commands[action] = command;
        }

        return this;
    }

    /// <summary>批量注册（界面初始化时一次给全）</summary>
    public ShortcutRouter RegisterAll(IEnumerable<KeyValuePair<string, ICommand>> commands)
    {
        foreach (var (action, command) in commands)
        {
            Register(action, command);
        }

        return this;
    }

    /// <summary>没有命令、因而被跳过的动作（用于诊断界面提示）</summary>
    public IReadOnlyList<string> SkippedActions => _skipped;

    /// <summary>
    /// 把键绑定挂到指定元素（通常是窗口）。
    /// </summary>
    /// <returns>实际挂上的绑定数量</returns>
    public int Attach(UIElement root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var bindings = new List<InputBinding>();
        _skipped.Clear();

        foreach (var shortcut in AppShortcuts.All)
        {
            if (!_commands.TryGetValue(shortcut.Action, out var command))
            {
                _skipped.Add(shortcut.Action);
                continue;
            }

            // **正在文本框里打字时不响应导航类快捷键**：
            // 点单页点了一桌菜还没开单，在「临时菜品」名称框里打字时顺手按 F9，
            // 会把整个 DraftCart 连同页面一起丢掉（Navigate 会新建页面），没有任何提示。
            bindings.Add(new KeyBinding(
                new FocusAwareCommand(command),
                ParseKey(shortcut.Key),
                ModifierKeys.None));
        }

        root.InputBindings.Clear();
        foreach (var binding in bindings)
        {
            root.InputBindings.Add(binding);
        }

        return bindings.Count;
    }

    /// <summary>键名（F1~F24）转 WPF 的 <see cref="Key"/></summary>
    internal static Key ParseKey(string key)
    {
        if (!AppShortcuts.IsFunctionKey(key))
        {
            throw new ArgumentException($"不支持的快捷键：{key}（只允许 F1~F24）", nameof(key));
        }

        // WPF 的 Key 枚举里功能键就叫 F1、F2……，直接按名字解析
        var normalized = $"F{int.Parse(key[1..], CultureInfo.InvariantCulture)}";
        return (Key)Enum.Parse(typeof(Key), normalized, ignoreCase: false);
    }

    /// <summary>给界面提示用的文案，例如“F2 扫码收款”</summary>
    public static string Describe(AppShortcuts.Shortcut shortcut) => $"{shortcut.Key} {shortcut.Text}";
}
