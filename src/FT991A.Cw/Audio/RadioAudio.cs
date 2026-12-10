// FT991A-CTRL — abbinamento tra la porta CAT e la scheda audio USB della stessa radio
// Copyright (C) 2026 IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace FT991A.Ctrl.Cw;

/// <summary>Un dispositivo presente in Windows (Gestione dispositivi): ID d'istanza, nome, contenitore e padre.</summary>
public sealed record PnpNode(string InstanceId, string? FriendlyName, Guid? ContainerId, string? Parent);

/// <summary>
/// Riconosce la scheda audio della radio a partire dalla sua porta CAT, senza trasmettere nulla. Nel FT-991A
/// il bridge seriale CP210x e la scheda audio «USB Audio CODEC» stanno dietro lo stesso hub USB interno:
/// Windows dà loro lo stesso contenitore (ContainerId) oppure, almeno, lo stesso hub padre. I punti di
/// registrazione di Windows (SWD\MMDEVAPI\{0.0.1.…}) portano il nome che PortAudio mostra e il contenitore
/// dell'hardware. Con due radio uguali collegate al PC si sceglie così la scheda giusta.
/// </summary>
public static class RadioAudio
{
    // il contenitore «questo computer»: ci stanno le schede audio interne, non vale come abbinamento
    private static readonly Guid ComputerContainer = new("00000000-0000-0000-ffff-ffffffffffff");

    /// <summary>
    /// Filtro «questa scheda è della radio collegata a <paramref name="comPort"/>» per
    /// <see cref="AudioDevices.Find(AudioApi, string?, Func{AudioDevice, bool}?)"/>. Legge i dispositivi di
    /// Windows solo alla prima chiamata; null se la porta non è indicata.
    /// </summary>
    public static Func<AudioDevice, bool>? Filter(string? comPort)
    {
        if (string.IsNullOrWhiteSpace(comPort)) return null;
        var nodes = new Lazy<IReadOnlyList<PnpNode>>(ReadPresent);
        return d => IsRadioAudio(nodes.Value, comPort, d.Name);
    }

    /// <summary>Le schede di <paramref name="devices"/> abbinate alla porta (di solito una sola).</summary>
    public static IReadOnlyList<AudioDevice> PairedWith(IEnumerable<AudioDevice> devices, string? comPort)
    {
        var f = Filter(comPort);
        return f is null ? Array.Empty<AudioDevice>() : devices.Where(f).ToList();
    }

    /// <summary>La scheda di nome <paramref name="audioName"/> (come la mostra PortAudio) è dietro lo stesso hub USB di <paramref name="comPort"/>?</summary>
    public static bool IsRadioAudio(IReadOnlyList<PnpNode> nodes, string comPort, string audioName)
    {
        var byId = new Dictionary<string, PnpNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes) byId[n.InstanceId] = n;

        var com = nodes.FirstOrDefault(n => n.FriendlyName != null &&
            n.FriendlyName.TrimEnd().EndsWith($"({comPort.Trim()})", StringComparison.OrdinalIgnoreCase));
        if (com is null) return false;
        var comHub = HubOf(com, byId);

        foreach (var ep in Endpoints(nodes, audioName))
        {
            if (ep.ContainerId is not Guid c || c == ComputerContainer || c == Guid.Empty) continue;
            if (com.ContainerId == c) return true;
            // contenitori diversi: si confrontano gli hub dei dispositivi USB del contenitore della scheda
            if (comHub != null && nodes.Any(n => n.ContainerId == c && IsUsbDevice(n) &&
                                                 string.Equals(n.Parent, comHub, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    // punti di registrazione con quel nome: identico, tagliato da MME, oppure (se uno solo) uguale a meno del numero «5-»
    private static IEnumerable<PnpNode> Endpoints(IReadOnlyList<PnpNode> nodes, string audioName)
    {
        var capture = nodes.Where(n => n.InstanceId.StartsWith(@"SWD\MMDEVAPI\{0.0.1.", StringComparison.OrdinalIgnoreCase)
                                       && !string.IsNullOrWhiteSpace(n.FriendlyName)).ToList();
        var name = audioName.Trim();
        var direct = capture.Where(n => string.Equals(n.FriendlyName!.Trim(), name, StringComparison.OrdinalIgnoreCase)
                                        || (name.Length >= 20 && n.FriendlyName!.StartsWith(name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (direct.Count > 0) return direct;
        var b = AudioDevices.BaseName(name);
        var loose = capture.Where(n => AudioDevices.BaseName(n.FriendlyName!).StartsWith(b, StringComparison.OrdinalIgnoreCase)
                                       || b.StartsWith(AudioDevices.BaseName(n.FriendlyName!), StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? loose : Array.Empty<PnpNode>();
    }

    // dispositivo USB vero e proprio (non un'interfaccia «&MI_xx» di un dispositivo composito)
    private static bool IsUsbDevice(PnpNode n) =>
        n.InstanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(n.InstanceId, "&MI_", RegexOptions.IgnoreCase);

    /// <summary>L'hub a cui è collegato il dispositivo USB che contiene <paramref name="n"/>.</summary>
    private static string? HubOf(PnpNode n, Dictionary<string, PnpNode> byId)
    {
        var cur = n;
        for (int depth = 0; depth < 8 && cur != null; depth++)
        {
            if (IsUsbDevice(cur)) return cur.Parent;
            cur = cur.Parent != null && byId.TryGetValue(cur.Parent, out var p) ? p : null;
        }
        return null;
    }

    // ---- lettura da Windows (SetupAPI) ----------------------------------------------------------------

    /// <summary>I dispositivi presenti con nome, contenitore e padre; vuoto se Windows non risponde.</summary>
    public static IReadOnlyList<PnpNode> ReadPresent()
    {
        var list = new List<PnpNode>();
        if (!OperatingSystem.IsWindows()) return list;
        IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var buf = new byte[2048];
            var idBuf = new char[512];
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                if (!SetupDiGetDeviceInstanceIdW(set, ref data, idBuf, (uint)idBuf.Length, out uint idLen) || idLen == 0) continue;
                string id = new string(idBuf, 0, (int)idLen - 1);
                string? name = PropString(set, ref data, FriendlyNameKey, buf) ?? PropString(set, ref data, DeviceDescKey, buf);
                string? parent = PropString(set, ref data, ParentKey, buf);
                Guid? container = null;
                var key = ContainerIdKey;
                if (SetupDiGetDevicePropertyW(set, ref data, ref key, out uint type, buf, (uint)buf.Length, out uint size, 0)
                    && type == DEVPROP_TYPE_GUID && size == 16)
                    container = new Guid(buf.AsSpan(0, 16));
                list.Add(new PnpNode(id, name, container, parent));
            }
        }
        catch (Exception) { /* senza abbinamento si sceglie per nome */ }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    private static string? PropString(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key, byte[] buf)
    {
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out uint type, buf, (uint)buf.Length, out uint size, 0)
            || type != DEVPROP_TYPE_STRING || size < 2) return null;
        var s = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        return s.Length == 0 ? null : s;
    }

    private const uint DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4;
    private const uint DEVPROP_TYPE_GUID = 0x0D, DEVPROP_TYPE_STRING = 0x12;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }

    private static readonly DEVPROPKEY DeviceDescKey = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    private static readonly DEVPROPKEY FriendlyNameKey = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    private static readonly DEVPROPKEY ContainerIdKey = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
    private static readonly DEVPROPKEY ParentKey = new("4340a6c5-93fa-4706-972c-7b648008a5a7", 8);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, [Out] char[] id, uint size, out uint required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type,
                                                         byte[] buffer, uint size, out uint required, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
