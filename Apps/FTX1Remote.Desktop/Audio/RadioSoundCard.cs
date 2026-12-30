namespace FTX1Remote.Desktop.Audio;

/// Finds the FTX-1's own sound card on this computer: a USB sound card with the
/// radio's CP2105 (10c4:ea70) on the same USB hub, the one inside the radio.
internal static class RadioSoundCard
{
    /// Whether an ALSA device name leads to one of these cards.
    public static bool Is(string device, IReadOnlyList<string> cards) =>
        cards.Any(card => device.Contains($"CARD={card},", StringComparison.Ordinal) || device.EndsWith($"CARD={card}", StringComparison.Ordinal));

    /// The card ids (as in "plughw:CARD=id"); usually none.
    public static IReadOnlyList<string> Find(string sys = "/sys")
    {
        var found = new List<string>();
        try
        {
            foreach (var card in Directory.EnumerateDirectories(Path.Combine(sys, "class/sound"), "card*"))
            {
                // cardN is a link, and so is its "device": the card's USB interface,
                // whose parent is the USB device, whose parent is the hub.
                var real = new DirectoryInfo(card).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? card;
                var device = new DirectoryInfo(Path.Combine(real, "device")).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (device is null)
                {
                    continue;
                }
                if (Directory.GetParent(device) is not { Parent: { Exists: true } hub } usb
                    || !File.Exists(Path.Combine(usb.FullName, "idVendor")))
                {
                    continue;
                }
                if (hub.EnumerateDirectories().Any(d => Is(d, "idVendor", "10c4") && Is(d, "idProduct", "ea70")))
                {
                    found.Add(File.ReadAllText(Path.Combine(card, "id")).Trim());
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No sound cards, or one just unplugged.
        }
        return found;

        static bool Is(DirectoryInfo device, string name, string value)
        {
            var path = Path.Combine(device.FullName, name);
            return File.Exists(path) && File.ReadAllText(path).Trim() == value;
        }
    }
}
