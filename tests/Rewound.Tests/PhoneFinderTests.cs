using System.Security.Authentication;
using Rewound.Core.Snapshots;
using Rewound.Device;

namespace Rewound.Tests;

/// <summary>An iPhone on Wi-Fi drops off Apple's list and comes back: Rewound waits for it and tries a cut-off read again.</summary>
public class PhoneFinderTests
{
    static readonly HashSet<string> Mine = ["MINE"];
    static UsbmuxDevice Wifi(long id = 1, string udid = "MINE") => new(id, udid, "Network");
    static UsbmuxDevice Cable(long id = 9, string udid = "MINE") => new(id, udid, "USB");

    int _seconds;
    /// <summary>A finder on a made-up clock: <paramref name="at"/> is what's connected after that many seconds.</summary>
    PhoneFinder Finder(Func<int, UsbmuxDevice[]> at) => new(() => [.. at(_seconds)], (time, _) => _seconds += (int)time.TotalSeconds);

    [Fact]
    public void Prefers_the_cable_and_ignores_other_phones()
    {
        Assert.Equal(Cable(), PhoneFinder.Pick([Wifi(), Cable()], Mine));
        Assert.Equal(Wifi(), PhoneFinder.Pick([Cable(udid: "OTHER"), Wifi()], Mine));
        Assert.Null(PhoneFinder.Pick([Cable(udid: "OTHER")], Mine));
    }

    [Fact]
    public void Waits_for_a_napping_phone()
    {
        int told = 0;
        var finder = Finder(s => s < 27 ? [] : [Wifi()]);
        Assert.Equal(Wifi(), finder.Find(Mine, PhoneFinder.WifiPatience, () => told++));
        Assert.Equal(27, _seconds);
        Assert.Equal(1, told);
    }

    [Fact]
    public void Gives_up_on_a_phone_that_left()
    {
        Assert.Null(Finder(_ => []).Find(Mine, TimeSpan.FromSeconds(30)));
        Assert.Equal(30, _seconds);
        _seconds = 0;
        Assert.Null(Finder(_ => []).Find(Mine, TimeSpan.Zero));
        Assert.Equal(0, _seconds);
        Assert.Null(Finder(_ => throw new IOException("no service")).Find(Mine, TimeSpan.FromSeconds(2)));
        Assert.Null(Finder(_ => [Wifi()]).Find(new HashSet<string>(), PhoneFinder.WifiPatience));
    }

    [Fact]
    public void Stops_waiting_when_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        var finder = new PhoneFinder(() => [], (_, _) => cancel.Cancel());
        Assert.Throws<OperationCanceledException>(() => finder.Find(Mine, PhoneFinder.WifiPatience, null, cancel.Token));
    }

    [Fact]
    public void Reads_again_when_Wifi_cuts_it_off_with_the_new_device_number()
    {
        var used = new List<long>();
        int told = 0;
        string got = Finder(s => s < 20 ? [] : [Wifi(2)]).Read(Wifi(1), d =>
        {
            used.Add(d.DeviceId);
            return d.DeviceId == 1 ? throw new IOException("cut off") : "read";
        }, _ => told++);
        Assert.Equal("read", got);
        Assert.Equal([1, 2], used);
        Assert.Equal(1, told);
    }

    [Fact]
    public void Read_gives_up_after_a_few_tries_or_when_the_phone_is_gone()
    {
        int tries = 0;
        Assert.Throws<AuthenticationException>(() =>
            Finder(_ => [Wifi()]).Read<string>(Wifi(), _ => { tries++; throw new AuthenticationException(); }));
        Assert.Equal(PhoneFinder.Tries, tries);

        tries = 0;
        Assert.Throws<IOException>(() => Finder(_ => []).Read<string>(Wifi(), _ => { tries++; throw new IOException(); }));
        Assert.Equal(1, tries);
    }

    [Fact]
    public void A_cable_read_or_another_kind_of_error_isnt_tried_again()
    {
        int tries = 0;
        Assert.Throws<IOException>(() => Finder(_ => [Cable()]).Read<string>(Cable(), _ => { tries++; throw new IOException(); }));
        Assert.Throws<InvalidDataException>(() => Finder(_ => [Wifi()]).Read<string>(Wifi(), _ => { tries++; throw new InvalidDataException(); }));
        Assert.Equal(2, tries);
    }
}
