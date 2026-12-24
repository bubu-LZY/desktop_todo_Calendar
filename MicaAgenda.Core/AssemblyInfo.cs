using System.Runtime.CompilerServices;

// 跨平台单测会直接断言内部类型（如 MCP 工具逻辑、日期换算、统计汇总等 internal 成员），
// 它们位于 MicaAgenda.Core，测试工程通过这里声明可见性。
[assembly: InternalsVisibleTo("MicaAgenda.Tests")]

// Windows 测试工程同理：AutoStartService / HighPriorityStartupService 搬进 Core 后，
// 它们拼命令行、查注册表的内部方法要靠这里才能被测到。
[assembly: InternalsVisibleTo("MicaAgenda.Tests.Windows")]