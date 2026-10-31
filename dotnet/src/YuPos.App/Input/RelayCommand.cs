using System.Windows.Input;

namespace YuPos.App.Input;

/// <summary>
/// 最简命令实现。
/// </summary>
/// <remarks>
/// 为了一个"点一下就执行"的命令去引 MVVM 框架不值得。
/// 需要 <c>CanExecute</c> 变化通知时再换成带事件的版本，现在用不上。
/// </remarks>
public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            _execute();
        }
    }

    /// <summary>手动触发 CanExecute 变化（绑定到界面后由外部调用）</summary>
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
