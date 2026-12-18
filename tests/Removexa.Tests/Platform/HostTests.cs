namespace Removexa.Tests.Platform;

public class HostTests
{
    [Theory]
    [InlineData("NAME=\"CachyOS Linux\"\nID=cachyos\nID_LIKE=arch", Family.Arch, "CachyOS Linux")]
    [InlineData("NAME=\"EndeavourOS\"\nID=\"endeavouros\"\nID_LIKE=\"arch\"", Family.Arch, "EndeavourOS")]
    [InlineData("NAME=\"Zorin OS\"\nVERSION_ID=\"17\"\nID=zorin\nID_LIKE=\"ubuntu debian\"", Family.Debian, "Zorin OS 17")]
    [InlineData("NAME=\"Fedora Linux\"\nVERSION_ID=43\nID=fedora", Family.Fedora, "Fedora Linux 43")]
    [InlineData("NAME=\"openSUSE Tumbleweed\"\nID=\"opensuse-tumbleweed\"", Family.Suse, "openSUSE Tumbleweed")]
    [InlineData("", Family.OtherLinux, "Linux")]
    public void Recognises_the_supported_families(string text, Family family, string name) =>
        Assert.Equal(new Host(family, name), Host.FromOsRelease(text));
}
