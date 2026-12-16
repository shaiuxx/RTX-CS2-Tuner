using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RTXCS2Tuner;

internal enum DrsValueType : int
{
    Dword = 0,
    Binary = 1,
    AnsiString = 2,
    UnicodeString = 3,
    Qword = 4
}

internal sealed record SavedSettingEntry(
    uint Id,
    int Type,
    uint? Dword = null,
    ulong? Qword = null,
    string? Text = null,
    string? BinaryBase64 = null);

internal sealed record DetectedGpuInfo(
    bool IsNvidiaAvailable,
    string Name,
    RtxSeries Series,
    uint ArchitectureId,
    uint DriverVersion,
    string FormattedDriverVersion,
    uint MemoryBusBits = 0,
    uint VramMegabytes = 0);

internal static class NvApiInterop
{
    public const uint RecommendedDriverVersion = 62140u;
    public const uint MinimumDriverVersion = 57000u;

    private const int UnicodeBytes = 4096;
    private const int BinaryMaxBytes = 4096;
    private const int SettingStructSize = 12320;
    private const uint SettingStructVersion = 0x00013020u;
    private const int ProfileStructSize = 4116;
    private const uint ProfileStructVersion = 0x00011014u;
    private const int AppStructSize = 20492;
    private const uint AppStructVersion = 0x0004500Cu;

    private const int OffsetSettingId = 4100;
    private const int OffsetSettingType = 4104;
    private const int OffsetSettingLocation = 4108;
    private const int OffsetIsCurrentPredefined = 4112;
    private const int OffsetCurrentValue = 8220;

    private const int OffsetProfileGpuSupport = 4100;
    private const int OffsetProfileIsPredefined = 4104;
    private const int OffsetProfileNumOfSettings = 4112;

    private const int NvApiEndEnumeration = -7;
    private const int NvApiSettingNotFound = -160;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApiInitializeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SysGetDriverAndBranchVersionDelegate(out uint driverVersion, [Out] byte[] buildBranch);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumPhysicalGpusDelegate([Out] IntPtr[] handles, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GpuGetFullNameDelegate(IntPtr gpuHandle, [Out] byte[] nameBuffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GpuGetArchInfoDelegate(IntPtr gpuHandle, IntPtr archInfoPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GpuGetUIntPropertyDelegate(IntPtr gpuHandle, out uint value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsCreateSessionDelegate(out IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsDestroySessionDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsLoadSettingsDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsSaveSettingsDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsFindProfileByNameDelegate(IntPtr session, IntPtr profileNameUnicode, out IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsFindApplicationByNameDelegate(IntPtr session, IntPtr appNameUnicode, out IntPtr profile, IntPtr appInfoPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsCreateProfileDelegate(IntPtr session, IntPtr profileInfoPtr, out IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsCreateApplicationDelegate(IntPtr session, IntPtr profile, IntPtr appInfoPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsGetProfileInfoDelegate(IntPtr session, IntPtr profile, IntPtr profileInfoPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsEnumSettingsDelegate(IntPtr session, IntPtr profile, uint startIndex, ref uint count, IntPtr settingsArrayPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsGetSettingInternalDelegate(IntPtr session, IntPtr profile, uint settingId, IntPtr settingPtr, ref uint reserved);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsSetSettingInternalDelegate(IntPtr session, IntPtr profile, IntPtr settingPtr, uint x, uint y);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsDeleteProfileSettingDelegate(IntPtr session, IntPtr profile, uint settingId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsRestoreProfileDefaultSettingDelegate(IntPtr session, IntPtr profile, uint settingId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DrsRestoreProfileDefaultDelegate(IntPtr session, IntPtr profile);

    private static bool _initialized;
    private static readonly object SyncRoot = new();

    private static NvApiInitializeDelegate? _initialize;
    private static SysGetDriverAndBranchVersionDelegate? _getDriverVersion;
    private static EnumPhysicalGpusDelegate? _enumGpus;
    private static GpuGetFullNameDelegate? _getFullName;
    private static GpuGetArchInfoDelegate? _getArchInfo;
    private static GpuGetUIntPropertyDelegate? _getRamBusWidth;
    private static GpuGetUIntPropertyDelegate? _getVramSizeKb;
    private static DrsCreateSessionDelegate? _createSession;
    private static DrsDestroySessionDelegate? _destroySession;
    private static DrsLoadSettingsDelegate? _loadSettings;
    private static DrsSaveSettingsDelegate? _saveSettings;
    private static DrsFindProfileByNameDelegate? _findProfileByName;
    private static DrsFindApplicationByNameDelegate? _findAppByName;
    private static DrsCreateProfileDelegate? _createProfile;
    private static DrsCreateApplicationDelegate? _createApp;
    private static DrsGetProfileInfoDelegate? _getProfileInfo;
    private static DrsEnumSettingsDelegate? _enumSettings;
    private static DrsGetSettingInternalDelegate? _getSetting;
    private static DrsSetSettingInternalDelegate? _setSetting;
    private static DrsDeleteProfileSettingDelegate? _deleteProfileSetting;
    private static DrsRestoreProfileDefaultSettingDelegate? _restoreProfileDefaultSetting;
    private static DrsRestoreProfileDefaultDelegate? _restoreProfileDefault;

    private static T? Resolve<T>(uint id) where T : Delegate
    {
        IntPtr ptr;
        try
        {
            ptr = QueryInterface(id);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }

        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    public static bool EnsureInitialized()
    {
        lock (SyncRoot)
        {
            if (_initialized)
            {
                return true;
            }

            _initialize = Resolve<NvApiInitializeDelegate>(0x0150E828u);
            if (_initialize is null || _initialize() != 0)
            {
                return false;
            }

            _getDriverVersion = Resolve<SysGetDriverAndBranchVersionDelegate>(0x2926AAADu);
            _enumGpus = Resolve<EnumPhysicalGpusDelegate>(0xE5AC921Fu);
            _getFullName = Resolve<GpuGetFullNameDelegate>(0xCEEE8E9Fu);
            _getArchInfo = Resolve<GpuGetArchInfoDelegate>(0xD8265D24u);
            _getRamBusWidth = Resolve<GpuGetUIntPropertyDelegate>(0x7975C581u);
            _getVramSizeKb = Resolve<GpuGetUIntPropertyDelegate>(0x46FBEB03u);
            _createSession = Resolve<DrsCreateSessionDelegate>(0x0694D52Eu);
            _destroySession = Resolve<DrsDestroySessionDelegate>(0xDAD9CFF8u);
            _loadSettings = Resolve<DrsLoadSettingsDelegate>(0x375DBD6Bu);
            _saveSettings = Resolve<DrsSaveSettingsDelegate>(0xFCBC7E14u);
            _findProfileByName = Resolve<DrsFindProfileByNameDelegate>(0x7E4A9A0Bu);
            _findAppByName = Resolve<DrsFindApplicationByNameDelegate>(0xEEE566B2u);
            _createProfile = Resolve<DrsCreateProfileDelegate>(0xCC176068u);
            _createApp = Resolve<DrsCreateApplicationDelegate>(0x4347A9DEu);
            _getProfileInfo = Resolve<DrsGetProfileInfoDelegate>(0x61CD6FD6u);
            _enumSettings = Resolve<DrsEnumSettingsDelegate>(0xCFD6983Eu);
            _getSetting = Resolve<DrsGetSettingInternalDelegate>(0xEA99498Du);
            _setSetting = Resolve<DrsSetSettingInternalDelegate>(0x8A2CF5F5u);
            _deleteProfileSetting = Resolve<DrsDeleteProfileSettingDelegate>(0xD20D29DFu);
            _restoreProfileDefaultSetting = Resolve<DrsRestoreProfileDefaultSettingDelegate>(0x7DD5B261u);
            _restoreProfileDefault = Resolve<DrsRestoreProfileDefaultDelegate>(0xFA5F6134u);

            _initialized = _createSession is not null
                && _destroySession is not null
                && _loadSettings is not null
                && _saveSettings is not null
                && _findProfileByName is not null
                && _getProfileInfo is not null
                && _enumSettings is not null
                && _setSetting is not null;

            return _initialized;
        }
    }

    public static bool IsDriverVersionSupported(uint driverVersion)
    {
        return driverVersion == 0 || driverVersion >= MinimumDriverVersion;
    }

    public static bool IsDriverVersionRecommended(uint driverVersion)
    {
        return driverVersion >= RecommendedDriverVersion;
    }

    public static string FormatDriverVersion(uint driverVersion)
    {
        return driverVersion == 0
            ? "Unknown"
            : $"{driverVersion / 100}.{driverVersion % 100:D2}";
    }

    public static uint ReadDriverVersion()
    {
        if (!EnsureInitialized() || _getDriverVersion is null)
        {
            return 0;
        }

        var branch = new byte[64];
        return _getDriverVersion(out uint version, branch) == 0 ? version : 0;
    }

    public static DetectedGpuInfo DetectInstalledGpu()
    {
        if (!EnsureInitialized() || _enumGpus is null)
        {
            return new DetectedGpuInfo(false, "No NVIDIA GPU detected", RtxSeries.Unsupported, 0, 0, "Unknown");
        }

        uint driverVersion = ReadDriverVersion();
        string formattedDriver = FormatDriverVersion(driverVersion);

        var handles = new IntPtr[64];
        if (_enumGpus(handles, out uint count) != 0 || count == 0)
        {
            return new DetectedGpuInfo(false, "No NVIDIA GPU detected", RtxSeries.Unsupported, 0, driverVersion, formattedDriver);
        }

        DetectedGpuInfo? best = null;
        for (int i = 0; i < count; i++)
        {
            IntPtr gpu = handles[i];
            string name = ReadGpuName(gpu);
            uint archId = ReadGpuArchId(gpu);
            RtxSeries series = ClassifyRtxSeries(archId, name);
            uint busBits = _getRamBusWidth is not null && _getRamBusWidth(gpu, out uint bw) == 0 ? bw : 0u;
            uint vramMb = _getVramSizeKb is not null && _getVramSizeKb(gpu, out uint vk) == 0 ? vk / 1024u : 0u;
            var candidate = new DetectedGpuInfo(true, name, series, archId, driverVersion, formattedDriver, busBits, vramMb);
            if (best is null || candidate.Series > best.Series)
            {
                best = candidate;
            }
        }

        return best ?? new DetectedGpuInfo(false, "No NVIDIA GPU detected", RtxSeries.Unsupported, 0, driverVersion, formattedDriver);
    }

    private static string ReadGpuName(IntPtr gpu)
    {
        if (_getFullName is null)
        {
            return "NVIDIA GPU";
        }

        var buffer = new byte[64];
        if (_getFullName(gpu, buffer) != 0)
        {
            return "NVIDIA GPU";
        }

        int len = Array.IndexOf(buffer, (byte)0);
        if (len < 0) len = buffer.Length;
        string text = Encoding.UTF8.GetString(buffer, 0, len).Trim();
        return string.IsNullOrWhiteSpace(text) ? "NVIDIA GPU" : text;
    }

    private static uint ReadGpuArchId(IntPtr gpu)
    {
        if (_getArchInfo is null)
        {
            return 0;
        }

        IntPtr ptr = AllocZeroed(16);
        try
        {
            Marshal.WriteInt32(ptr, 0, unchecked((int)0x00020010u));
            if (_getArchInfo(gpu, ptr) == 0)
            {
                return unchecked((uint)Marshal.ReadInt32(ptr, 4));
            }

            ZeroBuffer(ptr, 16);
            Marshal.WriteInt32(ptr, 0, unchecked((int)0x0001000Cu));
            if (_getArchInfo(gpu, ptr) == 0)
            {
                return unchecked((uint)Marshal.ReadInt32(ptr, 4));
            }

            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static RtxSeries ClassifyRtxSeries(uint archId, string name)
    {
        if (archId >= 0x1A0u)
        {
            return RtxSeries.Series50;
        }
        if (archId >= 0x190u)
        {
            return RtxSeries.Series40;
        }
        if (archId >= 0x170u)
        {
            return RtxSeries.Series30;
        }
        if (archId == 0x160u && name.Contains("RTX", StringComparison.OrdinalIgnoreCase))
        {
            return RtxSeries.Series20;
        }

        if (Regex.IsMatch(name, @"\bRTX\s*50\d{2}\b", RegexOptions.IgnoreCase))
        {
            return RtxSeries.Series50;
        }
        if (Regex.IsMatch(name, @"\bRTX\s*40\d{2}\b", RegexOptions.IgnoreCase))
        {
            return RtxSeries.Series40;
        }
        if (Regex.IsMatch(name, @"\bRTX\s*30\d{2}\b", RegexOptions.IgnoreCase))
        {
            return RtxSeries.Series30;
        }
        if (Regex.IsMatch(name, @"(\bRTX\s*20\d{2}\b|\bTITAN\s+RTX\b)", RegexOptions.IgnoreCase))
        {
            return RtxSeries.Series20;
        }

        return RtxSeries.Unsupported;
    }

    public static (bool ProfileExisted, List<SavedSettingEntry> Settings) ReadCurrentCs2Snapshot()
    {
        return WithSession(session =>
        {
            if (!TryFindCs2Profile(session, out IntPtr profile))
            {
                return (false, new List<SavedSettingEntry>());
            }

            return (true, EnumerateUserOverrides(session, profile));
        });
    }

    public static (int Written, int Removed, List<string> Warnings) ApplySeriesProfile(
        RtxSeries series,
        IReadOnlySet<uint>? enabledIds = null,
        IReadOnlyDictionary<uint, uint>? customDwords = null,
        IReadOnlyDictionary<uint, ulong>? customQwords = null,
        IReadOnlyList<SavedSettingEntry>? uncheckedRestores = null,
        IReadOnlyList<uint>? uncheckedRemovals = null,
        Action<string>? log = null)
    {
        if (series == RtxSeries.Unsupported)
        {
            throw new InvalidOperationException("Unsupported GPU series.");
        }

        DetectedGpuInfo gpu = DetectInstalledGpu();
        if (gpu.DriverVersion > 0 && !IsDriverVersionRecommended(gpu.DriverVersion))
        {
            log?.Invoke($"Driver {gpu.FormattedDriverVersion} detected (621.40+ recommended; newer setting IDs unsupported by this driver will be skipped gracefully).");
        }

        var (dwords, qwords, excludedIds) = ProfileCatalog.BuildForSeries(series, gpu.MemoryBusBits);
        int written = 0;
        int removed = 0;
        var warnings = new List<string>();

        WithSession(session =>
        {
            IntPtr profile = FindOrCreateCs2Profile(session);

            foreach (uint excludedId in excludedIds)
            {
                try
                {
                    ClearSingleOverride(session, profile, excludedId);
                    removed++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Skipped clear 0x{excludedId:X8}: {ex.Message}");
                }
            }

            if (uncheckedRemovals is not null)
            {
                foreach (uint remId in uncheckedRemovals)
                {
                    try
                    {
                        ClearSingleOverride(session, profile, remId);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        string warn = $"Skipped clear 0x{remId:X8}: {ex.Message}";
                        warnings.Add(warn);
                        log?.Invoke(warn);
                    }
                }
            }

            if (uncheckedRestores is not null)
            {
                foreach (var entry in uncheckedRestores)
                {
                    try
                    {
                        WriteSavedSetting(session, profile, entry);
                        written++;
                    }
                    catch (Exception ex)
                    {
                        string warn = $"Skipped restore 0x{entry.Id:X8}: {ex.Message}";
                        warnings.Add(warn);
                        log?.Invoke(warn);
                    }
                }
            }

            foreach (var entry in dwords)
            {
                if (enabledIds is not null && !enabledIds.Contains(entry.Id)) continue;
                uint val = customDwords is not null && customDwords.TryGetValue(entry.Id, out uint ov) ? ov : entry.Value;
                try
                {
                    WriteDwordSetting(session, profile, entry.Id, val);
                    written++;
                }
                catch (Exception ex)
                {
                    string warn = $"Skipped 0x{entry.Id:X8} (0x{val:X8}): {ex.Message}";
                    warnings.Add(warn);
                    log?.Invoke(warn);
                }
            }

            foreach (var entry in qwords)
            {
                if (enabledIds is not null && !enabledIds.Contains(entry.Id)) continue;
                ulong val = customQwords is not null && customQwords.TryGetValue(entry.Id, out ulong ov) ? ov : entry.Value;
                try
                {
                    WriteQwordSetting(session, profile, entry.Id, val);
                    written++;
                }
                catch (Exception ex)
                {
                    string warn = $"Skipped 0x{entry.Id:X8} (0x{val:X16}): {ex.Message}";
                    warnings.Add(warn);
                    log?.Invoke(warn);
                }
            }

            SaveSession(session);
            return 0;
        });

        return (written, removed, warnings);
    }

    public static (int Restored, int Removed, List<string> Warnings) RestoreManagedDelta(
        IReadOnlyList<SavedSettingEntry> writes,
        IReadOnlyList<uint> removals,
        Action<string>? log = null)
    {
        int restored = 0;
        int removed = 0;
        var warnings = new List<string>();

        WithSession(session =>
        {
            if (!TryFindCs2Profile(session, out IntPtr profile))
            {
                if (writes.Count == 0)
                {
                    return 0;
                }
                profile = FindOrCreateCs2Profile(session);
            }

            foreach (uint id in removals)
            {
                try
                {
                    ClearSingleOverride(session, profile, id);
                    removed++;
                }
                catch (Exception ex)
                {
                    string warn = $"Could not clear 0x{id:X8}: {ex.Message}";
                    warnings.Add(warn);
                    log?.Invoke(warn);
                }
            }

            foreach (var entry in writes)
            {
                try
                {
                    WriteSavedSetting(session, profile, entry);
                    restored++;
                }
                catch (Exception ex)
                {
                    string warn = $"Could not restore 0x{entry.Id:X8}: {ex.Message}";
                    warnings.Add(warn);
                    log?.Invoke(warn);
                }
            }

            SaveSession(session);
            return 0;
        });

        return (restored, removed, warnings);
    }

    public static void RestoreSnapshot(bool profileExistedAtFirstBoot, IReadOnlyList<SavedSettingEntry> savedSettings)
    {
        WithSession(session =>
        {
            if (!TryFindCs2Profile(session, out IntPtr profile))
            {
                if (!profileExistedAtFirstBoot || savedSettings.Count == 0)
                {
                    return 0;
                }

                profile = FindOrCreateCs2Profile(session);
            }

            bool isPredefined = IsProfilePredefined(session, profile);
            if (isPredefined && _restoreProfileDefault is not null)
            {
                int restoreStatus = _restoreProfileDefault(session, profile);
                if (restoreStatus != 0)
                {
                    throw new InvalidOperationException($"DRS restore failed with status {restoreStatus}.");
                }
            }

            var remainingOverrides = EnumerateUserOverrides(session, profile);
            foreach (var item in remainingOverrides)
            {
                ClearSingleOverride(session, profile, item.Id);
            }

            foreach (var entry in savedSettings)
            {
                WriteSavedSetting(session, profile, entry);
            }

            SaveSession(session);
            return 0;
        });
    }

    private static T WithSession<T>(Func<IntPtr, T> action)
    {
        if (!EnsureInitialized() || _createSession is null || _destroySession is null || _loadSettings is null)
        {
            throw new InvalidOperationException("NVIDIA driver profile interface is unavailable.");
        }

        int createStatus = _createSession(out IntPtr session);
        if (createStatus != 0 || session == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Unable to open NVIDIA profile session ({createStatus}).");
        }

        try
        {
            int loadStatus = _loadSettings(session);
            if (loadStatus != 0)
            {
                throw new InvalidOperationException($"Unable to load NVIDIA driver profiles ({loadStatus}).");
            }

            return action(session);
        }
        finally
        {
            _destroySession(session);
        }
    }

    private static void SaveSession(IntPtr session)
    {
        int status = _saveSettings!(session);
        if (status != 0)
        {
            throw new InvalidOperationException($"Unable to save NVIDIA driver profiles ({status}). Run as Administrator.");
        }
    }

    private static bool TryFindCs2Profile(IntPtr session, out IntPtr profile)
    {
        profile = IntPtr.Zero;
        if (_findProfileByName is null)
        {
            return false;
        }

        foreach (string candidate in new[] { "Counter-strike 2", "Counter-Strike 2" })
        {
            IntPtr nameBuf = AllocUnicodeString(candidate);
            try
            {
                if (_findProfileByName(session, nameBuf, out profile) == 0 && profile != IntPtr.Zero)
                {
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(nameBuf);
            }
        }

        if (_findAppByName is not null)
        {
            foreach (string exe in new[] { "cs2.exe", "csgos2.exe" })
            {
                IntPtr exeBuf = AllocUnicodeString(exe);
                IntPtr appBuf = AllocZeroed(AppStructSize);
                try
                {
                    Marshal.WriteInt32(appBuf, 0, unchecked((int)AppStructVersion));
                    if (_findAppByName(session, exeBuf, out profile, appBuf) == 0 && profile != IntPtr.Zero)
                    {
                        return true;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(appBuf);
                    Marshal.FreeHGlobal(exeBuf);
                }
            }
        }

        profile = IntPtr.Zero;
        return false;
    }

    private static IntPtr FindOrCreateCs2Profile(IntPtr session)
    {
        if (TryFindCs2Profile(session, out IntPtr existing))
        {
            return existing;
        }

        if (_createProfile is null)
        {
            throw new InvalidOperationException("Counter-Strike 2 driver profile was not found.");
        }

        IntPtr profileBuf = AllocZeroed(ProfileStructSize);
        IntPtr createdProfile;
        try
        {
            Marshal.WriteInt32(profileBuf, 0, unchecked((int)ProfileStructVersion));
            WriteUnicodeInPlace(profileBuf, 4, "Counter-strike 2");
            Marshal.WriteInt32(profileBuf, OffsetProfileGpuSupport, 1);

            int status = _createProfile(session, profileBuf, out createdProfile);
            if (status != 0 || createdProfile == IntPtr.Zero)
            {
                throw new InvalidOperationException($"Unable to create Counter-Strike 2 profile ({status}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(profileBuf);
        }

        if (_createApp is not null)
        {
            foreach (string exe in new[] { "cs2.exe", "csgos2.exe" })
            {
                IntPtr appBuf = AllocZeroed(AppStructSize);
                try
                {
                    Marshal.WriteInt32(appBuf, 0, unchecked((int)AppStructVersion));
                    WriteUnicodeInPlace(appBuf, 8, exe);
                    WriteUnicodeInPlace(appBuf, 4104, "Counter-Strike 2");
                    _createApp(session, createdProfile, appBuf);
                }
                finally
                {
                    Marshal.FreeHGlobal(appBuf);
                }
            }
        }

        return createdProfile;
    }

    private static bool IsProfilePredefined(IntPtr session, IntPtr profile)
    {
        IntPtr infoBuf = AllocZeroed(ProfileStructSize);
        try
        {
            Marshal.WriteInt32(infoBuf, 0, unchecked((int)ProfileStructVersion));
            if (_getProfileInfo!(session, profile, infoBuf) != 0)
            {
                return false;
            }

            return Marshal.ReadInt32(infoBuf, OffsetProfileIsPredefined) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(infoBuf);
        }
    }

    private static uint GetProfileSettingCount(IntPtr session, IntPtr profile)
    {
        IntPtr infoBuf = AllocZeroed(ProfileStructSize);
        try
        {
            Marshal.WriteInt32(infoBuf, 0, unchecked((int)ProfileStructVersion));
            if (_getProfileInfo!(session, profile, infoBuf) != 0)
            {
                return 0;
            }

            return unchecked((uint)Marshal.ReadInt32(infoBuf, OffsetProfileNumOfSettings));
        }
        finally
        {
            Marshal.FreeHGlobal(infoBuf);
        }
    }

    private static List<SavedSettingEntry> EnumerateUserOverrides(IntPtr session, IntPtr profile)
    {
        var results = new List<SavedSettingEntry>();
        uint total = GetProfileSettingCount(session, profile);
        if (total == 0 || _enumSettings is null)
        {
            return results;
        }

        uint capacity = total + 16;
        IntPtr arrayBuf = AllocZeroed((int)capacity * SettingStructSize);
        try
        {
            for (int i = 0; i < capacity; i++)
            {
                Marshal.WriteInt32(arrayBuf, i * SettingStructSize, unchecked((int)SettingStructVersion));
            }

            uint fetched = capacity;
            int status = _enumSettings(session, profile, 0, ref fetched, arrayBuf);
            if (status != 0 && status != NvApiEndEnumeration)
            {
                throw new InvalidOperationException($"Unable to read Counter-Strike 2 profile settings ({status}).");
            }

            for (int i = 0; i < fetched; i++)
            {
                IntPtr itemPtr = IntPtr.Add(arrayBuf, i * SettingStructSize);
                int location = Marshal.ReadInt32(itemPtr, OffsetSettingLocation);
                uint isPredefined = unchecked((uint)Marshal.ReadInt32(itemPtr, OffsetIsCurrentPredefined));
                if (location != 0 || isPredefined != 0)
                {
                    continue;
                }

                uint id = unchecked((uint)Marshal.ReadInt32(itemPtr, OffsetSettingId));
                int type = Marshal.ReadInt32(itemPtr, OffsetSettingType);
                results.Add(ReadValueFromSettingStruct(itemPtr, id, type));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(arrayBuf);
        }

        return results;
    }

    private static SavedSettingEntry ReadValueFromSettingStruct(IntPtr itemPtr, uint id, int type)
    {
        return (DrsValueType)type switch
        {
            DrsValueType.Dword => new SavedSettingEntry(
                id,
                type,
                Dword: unchecked((uint)Marshal.ReadInt32(itemPtr, OffsetCurrentValue))),

            DrsValueType.Qword => new SavedSettingEntry(
                id,
                type,
                Qword: unchecked((ulong)Marshal.ReadInt64(itemPtr, OffsetCurrentValue))),

            DrsValueType.Binary => ReadBinaryEntry(itemPtr, id, type),

            DrsValueType.AnsiString => new SavedSettingEntry(
                id,
                type,
                Text: Marshal.PtrToStringAnsi(IntPtr.Add(itemPtr, OffsetCurrentValue)) ?? string.Empty),

            DrsValueType.UnicodeString => new SavedSettingEntry(
                id,
                type,
                Text: Marshal.PtrToStringUni(IntPtr.Add(itemPtr, OffsetCurrentValue)) ?? string.Empty),

            _ => new SavedSettingEntry(
                id,
                type,
                Dword: unchecked((uint)Marshal.ReadInt32(itemPtr, OffsetCurrentValue)))
        };
    }

    private static SavedSettingEntry ReadBinaryEntry(IntPtr itemPtr, uint id, int type)
    {
        uint length = unchecked((uint)Marshal.ReadInt32(itemPtr, OffsetCurrentValue));
        if (length > BinaryMaxBytes)
        {
            length = BinaryMaxBytes;
        }

        var data = new byte[length];
        if (length > 0)
        {
            Marshal.Copy(IntPtr.Add(itemPtr, OffsetCurrentValue + 4), data, 0, (int)length);
        }

        return new SavedSettingEntry(id, type, BinaryBase64: Convert.ToBase64String(data));
    }

    private static void ClearSingleOverride(IntPtr session, IntPtr profile, uint settingId)
    {
        if (_restoreProfileDefaultSetting is not null)
        {
            _restoreProfileDefaultSetting(session, profile, settingId);
        }

        if (_getSetting is not null && _deleteProfileSetting is not null)
        {
            IntPtr settingBuf = AllocZeroed(SettingStructSize);
            try
            {
                Marshal.WriteInt32(settingBuf, 0, unchecked((int)SettingStructVersion));
                uint reserved = 0;
                int status = _getSetting(session, profile, settingId, settingBuf, ref reserved);
                if (status == 0)
                {
                    int location = Marshal.ReadInt32(settingBuf, OffsetSettingLocation);
                    uint isPredefined = unchecked((uint)Marshal.ReadInt32(settingBuf, OffsetIsCurrentPredefined));
                    if (location == 0 && isPredefined == 0)
                    {
                        int delStatus = _deleteProfileSetting(session, profile, settingId);
                        if (delStatus != 0 && delStatus != NvApiSettingNotFound)
                        {
                            throw new InvalidOperationException($"Failed deleting setting 0x{settingId:X8} ({delStatus}).");
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(settingBuf);
            }
        }
        else if (_deleteProfileSetting is not null)
        {
            int status = _deleteProfileSetting(session, profile, settingId);
            if (status != 0 && status != NvApiSettingNotFound)
            {
                throw new InvalidOperationException($"Failed deleting setting 0x{settingId:X8} ({status}).");
            }
        }
    }

    private static void WriteDwordSetting(IntPtr session, IntPtr profile, uint id, uint value)
    {
        IntPtr buf = AllocZeroed(SettingStructSize);
        try
        {
            Marshal.WriteInt32(buf, 0, unchecked((int)SettingStructVersion));
            Marshal.WriteInt32(buf, OffsetSettingId, unchecked((int)id));
            Marshal.WriteInt32(buf, OffsetSettingType, (int)DrsValueType.Dword);
            Marshal.WriteInt32(buf, OffsetSettingLocation, 0);
            Marshal.WriteInt32(buf, OffsetCurrentValue, unchecked((int)value));

            int status = _setSetting!(session, profile, buf, 0, 0);
            if (status != 0)
            {
                throw new InvalidOperationException($"Failed writing setting 0x{id:X8} ({status}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void WriteQwordSetting(IntPtr session, IntPtr profile, uint id, ulong value)
    {
        IntPtr buf = AllocZeroed(SettingStructSize);
        try
        {
            Marshal.WriteInt32(buf, 0, unchecked((int)SettingStructVersion));
            Marshal.WriteInt32(buf, OffsetSettingId, unchecked((int)id));
            Marshal.WriteInt32(buf, OffsetSettingType, (int)DrsValueType.Qword);
            Marshal.WriteInt32(buf, OffsetSettingLocation, 0);
            Marshal.WriteInt64(buf, OffsetCurrentValue, unchecked((long)value));

            int status = _setSetting!(session, profile, buf, 0, 0);
            if (status != 0)
            {
                throw new InvalidOperationException($"Failed writing setting 0x{id:X8} ({status}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void WriteSavedSetting(IntPtr session, IntPtr profile, SavedSettingEntry entry)
    {
        switch ((DrsValueType)entry.Type)
        {
            case DrsValueType.Dword:
                WriteDwordSetting(session, profile, entry.Id, entry.Dword ?? 0u);
                return;

            case DrsValueType.Qword:
                WriteQwordSetting(session, profile, entry.Id, entry.Qword ?? 0UL);
                return;

            case DrsValueType.Binary:
            {
                byte[] raw = string.IsNullOrEmpty(entry.BinaryBase64)
                    ? []
                    : Convert.FromBase64String(entry.BinaryBase64);
                int len = Math.Min(raw.Length, BinaryMaxBytes);

                IntPtr buf = AllocZeroed(SettingStructSize);
                try
                {
                    Marshal.WriteInt32(buf, 0, unchecked((int)SettingStructVersion));
                    Marshal.WriteInt32(buf, OffsetSettingId, unchecked((int)entry.Id));
                    Marshal.WriteInt32(buf, OffsetSettingType, (int)DrsValueType.Binary);
                    Marshal.WriteInt32(buf, OffsetSettingLocation, 0);
                    Marshal.WriteInt32(buf, OffsetCurrentValue, len);
                    if (len > 0)
                    {
                        Marshal.Copy(raw, 0, IntPtr.Add(buf, OffsetCurrentValue + 4), len);
                    }

                    int status = _setSetting!(session, profile, buf, 0, 0);
                    if (status != 0)
                    {
                        throw new InvalidOperationException($"Failed restoring setting 0x{entry.Id:X8} ({status}).");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
                return;
            }

            case DrsValueType.AnsiString:
            {
                byte[] ansi = Encoding.ASCII.GetBytes(entry.Text ?? string.Empty);
                int len = Math.Min(ansi.Length, UnicodeBytes - 1);

                IntPtr buf = AllocZeroed(SettingStructSize);
                try
                {
                    Marshal.WriteInt32(buf, 0, unchecked((int)SettingStructVersion));
                    Marshal.WriteInt32(buf, OffsetSettingId, unchecked((int)entry.Id));
                    Marshal.WriteInt32(buf, OffsetSettingType, (int)DrsValueType.AnsiString);
                    Marshal.WriteInt32(buf, OffsetSettingLocation, 0);
                    if (len > 0)
                    {
                        Marshal.Copy(ansi, 0, IntPtr.Add(buf, OffsetCurrentValue), len);
                    }

                    int status = _setSetting!(session, profile, buf, 0, 0);
                    if (status != 0)
                    {
                        throw new InvalidOperationException($"Failed restoring setting 0x{entry.Id:X8} ({status}).");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
                return;
            }

            case DrsValueType.UnicodeString:
            {
                IntPtr buf = AllocZeroed(SettingStructSize);
                try
                {
                    Marshal.WriteInt32(buf, 0, unchecked((int)SettingStructVersion));
                    Marshal.WriteInt32(buf, OffsetSettingId, unchecked((int)entry.Id));
                    Marshal.WriteInt32(buf, OffsetSettingType, (int)DrsValueType.UnicodeString);
                    Marshal.WriteInt32(buf, OffsetSettingLocation, 0);
                    WriteUnicodeInPlace(buf, OffsetCurrentValue, entry.Text ?? string.Empty);

                    int status = _setSetting!(session, profile, buf, 0, 0);
                    if (status != 0)
                    {
                        throw new InvalidOperationException($"Failed restoring setting 0x{entry.Id:X8} ({status}).");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
                return;
            }
        }
    }

    private static IntPtr AllocZeroed(int byteCount)
    {
        IntPtr ptr = Marshal.AllocHGlobal(byteCount);
        ZeroBuffer(ptr, byteCount);
        return ptr;
    }

    private static void ZeroBuffer(IntPtr ptr, int byteCount)
    {
        var zeros = new byte[Math.Min(byteCount, 16384)];
        int offset = 0;
        while (offset < byteCount)
        {
            int chunk = Math.Min(zeros.Length, byteCount - offset);
            Marshal.Copy(zeros, 0, IntPtr.Add(ptr, offset), chunk);
            offset += chunk;
        }
    }

    private static IntPtr AllocUnicodeString(string value)
    {
        IntPtr ptr = AllocZeroed(UnicodeBytes);
        WriteUnicodeInPlace(ptr, 0, value);
        return ptr;
    }

    private static void WriteUnicodeInPlace(IntPtr basePtr, int byteOffset, string value)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(value);
        int maxCopy = Math.Min(bytes.Length, UnicodeBytes - 2);
        if (maxCopy > 0)
        {
            Marshal.Copy(bytes, 0, IntPtr.Add(basePtr, byteOffset), maxCopy);
        }
    }
}
