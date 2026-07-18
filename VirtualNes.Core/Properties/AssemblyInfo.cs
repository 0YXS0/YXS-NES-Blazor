using System.Runtime.CompilerServices;

// 允许测试项目访问 internal 成员（PAD 串行协议、NES 内部方法等）。
// 仅用于自动化测试，不改变 public API。
[assembly: InternalsVisibleTo("YXS-NES-Blazor.Tests")]
