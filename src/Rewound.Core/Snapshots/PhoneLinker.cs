using System.Security.Authentication;
using Rewound.Core.Storage;
using Rewound.Device;

namespace Rewound.Core.Snapshots;

public enum LinkOutcome { Linked, AdoptedImport, LinkedNewPhone, AlreadyLinked, OtherPhoneLinked }

public sealed record LinkResult(LinkOutcome Outcome, string PhoneName, string Message);

/// <summary>A phone that is connected right now: its name, or null when it's locked or hasn't trusted this PC.</summary>
public sealed record ConnectedPhone(UsbmuxDevice Device, string? Name, DeviceRow? Linked);

/// <summary>Links the connected phone to the profile. Talks to the phone read only, and never pairs.</summary>
public static class PhoneLinker
{
    /// <summary>Phones Apple Mobile Device Service sees, USB first, each once. Empty when the service isn't there.</summary>
    public static List<ConnectedPhone> Connected(RewoundStore store)
    {
        List<UsbmuxDevice> devices;
        try { devices = Usbmux.ListDevices(); }
        catch (IOException) { return []; }
        return devices.OrderBy(d => PhoneFinder.IsWifi(d) ? 1 : 0).DistinctBy(d => d.Udid)
            .Select(d => new ConnectedPhone(d, TryName(d), store.DeviceByUdid(d.Udid)))
            .ToList();
    }

    /// <summary>The phone's name, from a lockdown session. Null when it's locked or not trusted.</summary>
    public static string? TryName(UsbmuxDevice device)
    {
        try { using var c = PhoneConnection.Open(device); return c.Name; }
        catch (Exception e) when (e is IOException or AuthenticationException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Links <paramref name="phone"/>. The first phone adopts history imported from the prototype (it came from this
    /// profile's phone). A second phone needs <paramref name="newPhone"/>: the old one is retired and counting carries on.
    /// </summary>
    public static LinkResult Link(RewoundStore store, ConnectedPhone phone, bool newPhone = false, DateTimeOffset? now = null)
    {
        string name = phone.Name ?? throw new IOException("Couldn't talk to the phone. Unlock it and tap Trust if it asks.");
        var at = now ?? DateTimeOffset.Now;
        if (store.DeviceByUdid(phone.Device.Udid) is { } existing)
            return new(LinkOutcome.AlreadyLinked, existing.Name, $"\"{existing.Name}\" is already linked.");

        var active = store.Devices().Where(d => d.Udid != null && d.RetiredAt is null).ToList();
        var imported = store.Devices().FirstOrDefault(d => d.Udid is null && d.RetiredAt is null);

        if (active.Count > 0 && !newPhone)
            return new(LinkOutcome.OtherPhoneLinked, name, $"\"{active[0].Name}\" is already linked. Link this one as a new phone to replace it.");

        if (imported != null && active.Count == 0 && !newPhone)
        {
            store.UpdateDevice(imported.Id, phone.Device.Udid, name);
            return new(LinkOutcome.AdoptedImport, name, $"Linked \"{name}\". The history imported from MyRewound now belongs to it.");
        }

        store.InTransaction(() =>
        {
            foreach (var old in active.Concat(imported is null ? [] : [imported])) store.RetireDevice(old.Id, at);
            var added = store.AddDevice(phone.Device.Udid, name, at);
            if (active.Count > 0 || imported != null) store.InsertResetEvent(added.Id, at, null, "New phone linked");
            return added;
        });
        return newPhone
            ? new(LinkOutcome.LinkedNewPhone, name, $"Linked the new phone \"{name}\". Your history carries on.")
            : new(LinkOutcome.Linked, name, $"Linked \"{name}\".");
    }
}
