using System.Runtime.InteropServices;
using System.Text.Json;

namespace AutoDaily.Services;

/// <summary>
/// 執行期間把電腦靜音：把所有「目前沒靜音」的播放裝置設成靜音，結束後只恢復這些裝置，
/// 原本就靜音的不會被打開。被靜音的裝置會記在 muted-devices.json，
/// 程式中途當掉或被關掉時，下次開啟會自動恢復聲音。
/// </summary>
public static class SystemAudio
{
    private const uint DeviceStateActive = 0x1;
    private const int ClsctxAll = 0x17;

    /// <summary>設定靜音時附上的事件來源，讓其他程式知道是誰改的。</summary>
    private static readonly Guid EventContext = new("6F3C2A51-9C7E-4D5B-A6E1-2B8D7C4F0A93");

    private static string StatePath => Path.Combine(ConfigService.BaseDir, "muted-devices.json");

    /// <summary>上次靜音後沒有恢復（例如程式當掉）。</summary>
    public static bool HasPendingRestore => File.Exists(StatePath);

    /// <summary>把所有播放裝置靜音，傳回這次被靜音的裝置數（原本就靜音的不算）。</summary>
    public static int MuteAll()
    {
        var muted = ReadState();
        var context = EventContext;
        var count = 0;
        foreach (var (id, volume) in ActiveRenderDevices())
        {
            if (volume.GetMute(out var already) != 0 || already) continue;
            if (volume.SetMute(true, ref context) != 0) continue;
            count++;
            if (!muted.Contains(id)) muted.Add(id);
            // 每靜音一個就記下來，中途出錯也知道要恢復哪些
            WriteState(muted);
        }
        return count;
    }

    /// <summary>恢復之前被本程式靜音的裝置，傳回恢復的裝置數。</summary>
    public static int Restore()
    {
        var ids = ReadState();
        if (ids.Count == 0)
        {
            DeleteState();
            return 0;
        }

        var restored = 0;
        var context = EventContext;
        var enumerator = CreateEnumerator();
        foreach (var id in ids)
        {
            try
            {
                if (enumerator.GetDevice(id, out var device) != 0 || device == null) continue; // 裝置已拔除
                if (Activate(device) is { } volume && volume.SetMute(false, ref context) == 0) restored++;
            }
            catch (COMException)
            {
                // 裝置狀態改變，略過
            }
        }
        DeleteState();
        return restored;
    }

    /// <summary>目前每個播放裝置是否靜音（給自我測試比對用）。</summary>
    internal static Dictionary<string, bool> Snapshot()
    {
        var result = new Dictionary<string, bool>();
        foreach (var (id, volume) in ActiveRenderDevices())
            if (volume.GetMute(out var muted) == 0)
                result[id] = muted;
        return result;
    }

    private static List<(string Id, IAudioEndpointVolume Volume)> ActiveRenderDevices()
    {
        var list = new List<(string, IAudioEndpointVolume)>();
        var enumerator = CreateEnumerator();
        Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out var collection));
        if (collection.GetCount(out var count) != 0) return list;
        for (uint i = 0; i < count; i++)
        {
            if (collection.Item(i, out var device) != 0 || device == null) continue;
            if (device.GetId(out var id) != 0 || string.IsNullOrEmpty(id)) continue;
            if (Activate(device) is { } volume) list.Add((id, volume));
        }
        return list;
    }

    private static IMMDeviceEnumerator CreateEnumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

    private static IAudioEndpointVolume? Activate(IMMDevice device)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        return device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj) == 0 ? obj as IAudioEndpointVolume : null;
    }

    private static List<string> ReadState()
    {
        try
        {
            return File.Exists(StatePath)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StatePath)) ?? new()
                : new();
        }
        catch
        {
            return new();
        }
    }

    private static void WriteState(List<string> ids)
    {
        try
        {
            File.WriteAllText(StatePath, JsonSerializer.Serialize(ids));
        }
        catch
        {
            // 寫不進去也不影響靜音本身
        }
    }

    private static void DeleteState()
    {
        try
        {
            File.Delete(StatePath);
        }
        catch
        {
        }
    }

    // ───── Windows Core Audio（MMDevice API）─────

    private enum EDataFlow
    {
        Render = 0,
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
