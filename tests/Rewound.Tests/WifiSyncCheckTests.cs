using System.Text;
using Rewound.Core.Diagnostics;
using Xunit;

namespace Rewound.Tests;

/// <summary>iTunes' preferences: is "Sync with this iPhone over Wi-Fi" on for any device (NOTES §6)?</summary>
public class WifiSyncCheckTests
{
    // Made with Python's plistlib (an independent writer). "On" has two made-up devices and a UTF-16 key.
    const string On = "YnBsaXN0MDDUAQIDBAUHCAxeQXBwbGVMYW5ndWFnZXNkAEMAYQBmAOlfEBhNb2JpbGVEZXZpY2VXYWtldXBUb2tlbnNUYnd1aaEGUmVuUXjSCQoLC18QFzAwMDAwMDAwLVRFU1RERVZJQ0UwMDAxXxAXMDAwMDAwMDAtVEVTVERFVklDRTAwMDJIPHBsaXN0Lz4QAQgRIClESUtOUFVviZIAAAAAAAABAQAAAAAAAAANAAAAAAAAAAAAAAAAAAAAlA==";
    const string Off = "YnBsaXN0MDDSAQIDBV5BcHBsZUxhbmd1YWdlc18QGE1vYmlsZURldmljZVdha2V1cFRva2Vuc6EEUmVu0AgNHDc5PAAAAAAAAAEBAAAAAAAAAAYAAAAAAAAAAAAAAAAAAAA9";
    const string Never = "YnBsaXN0MDDRAQJeQXBwbGVMYW5ndWFnZXOhA1JlbggLGhwAAAAAAAABAQAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAHw==";

    const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>AppleLanguages</key>
            <array><string>en</string></array>
            <key>MobileDeviceWakeupTokens</key>
            <dict>
                <key>00000000-TESTDEVICE0001</key>
                <data>PHBsaXN0Lz4=</data>
            </dict>
        </dict>
        </plist>
        """;

    [Fact]
    public void Counts_the_devices_with_wifi_sync_on()
    {
        Assert.Equal(2, WifiSyncCheck.WifiSyncDevices(Convert.FromBase64String(On)));
        Assert.Equal(0, WifiSyncCheck.WifiSyncDevices(Convert.FromBase64String(Off)));
        Assert.Equal(0, WifiSyncCheck.WifiSyncDevices(Convert.FromBase64String(Never)));
        Assert.Equal(1, WifiSyncCheck.WifiSyncDevices(Encoding.UTF8.GetBytes(Xml)));
    }

    [Fact]
    public void Refuses_damaged_files()
    {
        var cut = Convert.FromBase64String(On)[..60];
        Assert.Throws<InvalidDataException>(() => WifiSyncCheck.WifiSyncDevices(cut));
        Assert.Throws<InvalidDataException>(() => WifiSyncCheck.WifiSyncDevices(Encoding.ASCII.GetBytes("bplist00 and then nothing useful at all, padded to forty bytes.")));
        Assert.Throws<InvalidDataException>(() => WifiSyncCheck.WifiSyncDevices(Encoding.UTF8.GetBytes("not a plist <")));
    }
}
