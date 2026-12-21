using RotorMonitor.Api.Monitoring.Services;


const string mac = "50814095F3A9";
foreach (var placeholder in new string?[] { "UNKNOWN", " unknown ", "", " ", null })
{
    if (MachineDisplayName.Resolve("MC-7", placeholder, mac) != "MC-7")
        throw new Exception("Placeholder overwrote a known machine name.");
    if (MachineDisplayName.Resolve(null, placeholder, mac) != mac)
        throw new Exception("Missing name must fall back to the stable machine ID.");
}
if (MachineDisplayName.Resolve("UNKNOWN", " MC-7 ", mac) != "MC-7" ||
    MachineDisplayName.Resolve("MC-7", "MC-8", mac) != "MC-8")
    throw new Exception("Valid names must repair placeholders and allow renames.");
Console.WriteLine("PASS: placeholder names cannot overwrite real names; first registration, recovery and renames work.");
