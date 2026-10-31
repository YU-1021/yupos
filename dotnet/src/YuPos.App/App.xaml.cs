using System.Windows;

namespace YuPos.App;

/// <summary>
/// 应用入口。P0 阶段只是能跑起来的骨架，
/// 启动编排（单实例锁 / 日志 / 预检 / 崩溃兜底）在 P8 生产化阶段接入。
/// </summary>
public partial class App : Application
{
}
