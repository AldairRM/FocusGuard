using FocusGuard.Domain.Applications;

namespace FocusGuard.UnitTests.Domain;

public class ProtectedExecutablesTests
{
    private static readonly string[] Directories = [@"C:\Windows", @"C:\Tools\FocusGuard\"];

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"D:\Portable\explorer.exe")]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe")]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData(@"c:\windows\SysWOW64\anything.exe")]
    [InlineData(@"C:\Tools\FocusGuard\FocusGuard.Desktop.exe")]
    [InlineData(@"C:\Tools\FocusGuard\sub\helper.exe")]
    public void Essential_or_own_executables_are_protected(string path)
    {
        Assert.True(ProtectedExecutables.IsProtected(ExecutablePath.Create(path), Directories));
    }

    [Theory]
    [InlineData(@"C:\Games\Steam\steam.exe")]
    [InlineData(@"C:\WindowsApps\game.exe")]
    [InlineData(@"C:\Tools\FocusGuardOther\app.exe")]
    public void Ordinary_executables_are_not_protected(string path)
    {
        Assert.False(ProtectedExecutables.IsProtected(ExecutablePath.Create(path), Directories));
    }
}
