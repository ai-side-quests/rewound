using System.Runtime.InteropServices;
using Rewound.Core.Text;

namespace Rewound.Tests;

public class CommandLineTests
{
    [Fact]
    public void Windows_splits_a_joined_command_line_into_the_same_arguments()
    {
        string[] args = [@"C:\Program Files\Rewound\Rewound.exe", "--settings", @"C:\My Files\", "", "plain", @"back\slash", "say \"hi\"", @"end\""quote", @"tab	here\\"];
        Assert.Equal(args, Split(CommandLine.Join(args)));
        Assert.Equal("--tray --page home", CommandLine.Join(["--tray", "--page", "home"]));
    }

    static string[] Split(string line)
    {
        IntPtr list = CommandLineToArgvW(line, out int count);
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(list); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
}
