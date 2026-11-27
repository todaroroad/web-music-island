// WebMusicIsland.cs (v2 - 120fps 零掉帧 GPU 合成优化 + 繁简转换三源自动搜词 + 面板内在线搜词与时间轴微调同步)
// - 彻底将 SMTC 轮询、进程快照与磁盘读写移出 UI 线程，拖拽采用原生 Win32 SetWindowPos 物理像素直驱
// - 前端双层预尺寸 GPU 仅动画 transform + opacity，零 width/height 重排、零实时高斯模糊回读
// - 内置 Win32 LCMapStringEx 繁转简 + 酷狗音乐 (Kugou) + 网易云音乐 + LRCLIB 三引擎自动与手动搜词，支持 ±0.5s 偏移记忆

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace WebMusicIsland
{
    #region Win32 & CoreAudio Interop
    internal static class NativeMethods
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_RESTORE = 9;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;

        public const byte VK_VOLUME_MUTE = 0xAD;
        public const byte VK_VOLUME_DOWN = 0xAE;
        public const byte VK_VOLUME_UP = 0xAF;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public const uint GW_OWNER = 4;

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        public static void EnablePerMonitorDpiV2()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware();
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int LCMapStringEx(string lpLocaleName, uint dwMapFlags, string lpSrcStr, int cchSrc, StringBuilder lpDestStr, int cchDest, IntPtr lpVersionInformation, IntPtr lpReserved, IntPtr sortHandle);

        public static string ToSimplifiedChinese(string input)
        {
            if (string.IsNullOrEmpty(input)) return input ?? "";
            try
            {
                var sb = new StringBuilder(input.Length + 4);
                int n = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, input, input.Length, sb, sb.Capacity, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                return n > 0 ? sb.ToString(0, n) : input;
            }
            catch { return input; }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    internal static class SystemVolumeHelper
    {
        private static Guid _volCtx = new Guid("7E92A11C-4B28-4D90-A7C2-89B345210F11");
        private static DateTime _lastZgCheckUtc = DateTime.MinValue;
        private static volatile bool _cachedZgRunning = false;

        // Cached check (every 5s on background worker, never stalls UI thread!)
        private static bool IsZgmicroSoftVolActive(out int zgPercent, out bool zgMuted)
        {
            zgPercent = 40;
            zgMuted = false;
            try
            {
                if ((DateTime.UtcNow - _lastZgCheckUtc).TotalSeconds > 5.0)
                {
                    _lastZgCheckUtc = DateTime.UtcNow;
                    try
                    {
                        using (Mutex m = Mutex.OpenExisting(@"Local\ZgmicroSoftVol_SingleInstance"))
                        {
                            _cachedZgRunning = true;
                        }
                    }
                    catch
                    {
                        Process[] procs = Process.GetProcessesByName("ZgmicroSoftVol");
                        _cachedZgRunning = (procs != null && procs.Length > 0);
                    }
                }
                if (!_cachedZgRunning) return false;

                string stateFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZgmicroSoftVol", "volume.txt");
                if (File.Exists(stateFile))
                {
                    string[] parts = File.ReadAllText(stateFile).Trim().Split(',');
                    int p;
                    if (parts.Length >= 1 && int.TryParse(parts[0], out p)) zgPercent = Math.Max(0, Math.Min(100, p));
                    bool mu;
                    if (parts.Length >= 2 && bool.TryParse(parts[1], out mu)) zgMuted = mu;
                }
                return true;
            }
            catch { return false; }
        }

        private static void TapMediaKey(byte vk)
        {
            NativeMethods.keybd_event(vk, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void ReadVolume(out int percent, out bool muted)
        {
            if (IsZgmicroSoftVolActive(out percent, out muted)) return;
            percent = 50;
            muted = false;
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                IMMDevice dev;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out dev) == 0 && dev != null)
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    object obj;
                    if (dev.Activate(ref iid, 1, IntPtr.Zero, out obj) == 0 && obj != null)
                    {
                        var epv = (IAudioEndpointVolume)obj;
                        float scalar = 0.5f;
                        epv.GetMasterVolumeLevelScalar(out scalar);
                        epv.GetMute(out muted);
                        percent = (int)Math.Round(Math.Max(0f, Math.Min(1f, scalar)) * 100f);
                    }
                }
            }
            catch { }
        }

        public static void AdjustDelta(int deltaPercent)
        {
            int cur; bool muted;
            if (IsZgmicroSoftVolActive(out cur, out muted))
            {
                TapMediaKey(deltaPercent > 0 ? NativeMethods.VK_VOLUME_UP : NativeMethods.VK_VOLUME_DOWN);
                return;
            }
            ReadVolume(out cur, out muted);
            SetVolume(cur + deltaPercent);
        }

        public static void ToggleMute()
        {
            int cur; bool muted;
            if (IsZgmicroSoftVolActive(out cur, out muted))
            {
                TapMediaKey(NativeMethods.VK_VOLUME_MUTE);
                return;
            }
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                IMMDevice dev;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out dev) == 0 && dev != null)
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    object obj;
                    if (dev.Activate(ref iid, 1, IntPtr.Zero, out obj) == 0 && obj != null)
                    {
                        var epv = (IAudioEndpointVolume)obj;
                        bool m = false;
                        epv.GetMute(out m);
                        epv.SetMute(!m, ref _volCtx);
                    }
                }
            }
            catch { }
        }

        public static void SetVolume(int targetPercent)
        {
            targetPercent = Math.Max(0, Math.Min(100, targetPercent));
            int cur; bool muted;
            if (IsZgmicroSoftVolActive(out cur, out muted))
            {
                int diff = targetPercent - cur;
                int steps = Math.Min(15, Math.Abs(diff) / 2);
                byte vk = diff >= 0 ? NativeMethods.VK_VOLUME_UP : NativeMethods.VK_VOLUME_DOWN;
                for (int i = 0; i < steps; i++) TapMediaKey(vk);
                return;
            }
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                IMMDevice dev;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out dev) == 0 && dev != null)
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    object obj;
                    if (dev.Activate(ref iid, 1, IntPtr.Zero, out obj) == 0 && obj != null)
                    {
                        var epv = (IAudioEndpointVolume)obj;
                        epv.SetMasterVolumeLevelScalar(targetPercent / 100f, ref _volCtx);
                        if (targetPercent > 0) epv.SetMute(false, ref _volCtx);
                    }
                }
            }
            catch { }
        }
    }
    #endregion

    #region WinRT Async Helper & 3-Engine Lyrics Search + Sync Engine
    internal static class WinRtAsync
    {
        public static Task<T> AsTask<T>(IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (info, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Completed) tcs.TrySetResult(info.GetResults());
                    else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT async failed"));
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            };
            return tcs.Task;
        }

        public static Task<TResult> AsTaskProgress<TResult, TProgress>(IAsyncOperationWithProgress<TResult, TProgress> op)
        {
            var tcs = new TaskCompletionSource<TResult>();
            op.Completed = (info, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Completed) tcs.TrySetResult(info.GetResults());
                    else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT async failed"));
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            };
            return tcs.Task;
        }
    }

    internal sealed class CachedLyricBundle
    {
        public List<Dictionary<string, object>> Lines = new List<Dictionary<string, object>>();
        public double Offset = 0.0;
    }

    internal static class LyricsFetcher
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        public static string GetSuggestedSearchQuery(string rawTitle, string rawArtist)
        {
            List<string> qs = BuildCleanQueries(rawTitle, rawArtist);
            return qs.Count > 0 ? qs[0] : (rawTitle ?? "");
        }

        private static string GetCachePath(string trackKey, string cacheDir)
        {
            Directory.CreateDirectory(cacheDir);
            return Path.Combine(cacheDir, ComputeHash(trackKey ?? "") + ".json");
        }

        public static void SaveOffset(string trackKey, double offset, string cacheDir)
        {
            if (string.IsNullOrEmpty(trackKey)) return;
            string path = GetCachePath(trackKey, cacheDir);
            if (!File.Exists(path)) return;
            try
            {
                CachedLyricBundle b = LoadCacheFile(path);
                if (b != null && b.Lines.Count > 0)
                {
                    b.Offset = Math.Round(offset, 2);
                    SaveCacheFile(path, b);
                }
            }
            catch { }
        }

        private static CachedLyricBundle LoadCacheFile(string path)
        {
            try
            {
                string txt = File.ReadAllText(path, Encoding.UTF8);
                object raw = Json.DeserializeObject(txt);
                var dict = raw as Dictionary<string, object>;
                if (dict != null && dict.ContainsKey("lines"))
                {
                    var b = new CachedLyricBundle();
                    if (dict.ContainsKey("offset") && dict["offset"] != null) b.Offset = Convert.ToDouble(dict["offset"]);
                    var arr = dict["lines"] as object[];
                    if (arr != null)
                    {
                        foreach (object o in arr)
                        {
                            var row = o as Dictionary<string, object>;
                            if (row != null) b.Lines.Add(row);
                        }
                    }
                    return b;
                }
                // Backward-compatible plain array format
                var legacyArr = raw as object[];
                if (legacyArr != null)
                {
                    var b = new CachedLyricBundle();
                    foreach (object o in legacyArr)
                    {
                        var row = o as Dictionary<string, object>;
                        if (row != null) b.Lines.Add(row);
                    }
                    return b;
                }
            }
            catch { }
            return null;
        }

        private static void SaveCacheFile(string path, CachedLyricBundle bundle)
        {
            try
            {
                var d = new Dictionary<string, object>();
                d["offset"] = bundle.Offset;
                d["lines"] = bundle.Lines;
                File.WriteAllText(path, Json.Serialize(d), new UTF8Encoding(false));
            }
            catch { }
        }

        public static CachedLyricBundle FetchAutoSyncedLyrics(string trackKey, string rawTitle, string rawArtist, double durationSec, string cacheDir)
        {
            string cachePath = GetCachePath(trackKey, cacheDir);
            if (File.Exists(cachePath))
            {
                var cached = LoadCacheFile(cachePath);
                if (cached != null && cached.Lines.Count > 0) return cached;
            }

            string expectedSong = ExtractCoreSongName(rawTitle);
            List<string> queries = BuildCleanQueries(rawTitle, rawArtist);
            List<Dictionary<string, object>> bestLines = null;
            double bestScore = -999;

            foreach (string q in queries)
            {
                var cands = SearchCandidatesInternal(q, expectedSong, durationSec, 5, true);
                foreach (var c in cands)
                {
                    double score = c.ContainsKey("_score") ? Convert.ToDouble(c["_score"]) : 0;
                    if (score < 45 || score <= bestScore) continue;

                    var lines = DownloadCandidateLines(c);
                    if (lines.Count >= 4)
                    {
                        double total = score + Math.Min(18, lines.Count * 0.22);
                        if (total > bestScore)
                        {
                            bestScore = total;
                            bestLines = lines;
                        }
                        if (bestScore >= 105) break;
                    }
                }
                if (bestScore >= 105) break;
            }

            var result = new CachedLyricBundle();
            if (bestLines != null && bestLines.Count > 0)
            {
                result.Lines = bestLines;
                SaveCacheFile(cachePath, result);
            }
            return result;
        }

        // Manual / Interactive Multi-Source Lyric Candidate Search (Kugou + NetEase + LRCLIB)
        public static List<Dictionary<string, object>> SearchCandidates(string query, double targetDurationSec, int perSourceLimit = 5)
        {
            return SearchCandidatesInternal(query, "", targetDurationSec, perSourceLimit, false);
        }

        private static List<Dictionary<string, object>> SearchCandidatesInternal(string query, string expectedSong, double targetDurationSec, int perSourceLimit, bool strictTitleMatch)
        {
            string qSimp = NativeMethods.ToSimplifiedChinese((query ?? "").Normalize(NormalizationForm.FormKC)).Trim();
            var all = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(qSimp)) return all;

            var tasks = new Task[]
            {
                Task.Run(() => SearchKugou(qSimp, expectedSong, targetDurationSec, perSourceLimit, strictTitleMatch)),
                Task.Run(() => SearchNetEase(qSimp, expectedSong, targetDurationSec, perSourceLimit, strictTitleMatch)),
                Task.Run(() => SearchLrclib(query, expectedSong, targetDurationSec, perSourceLimit, strictTitleMatch))
            };
            try { Task.WaitAll(tasks, 4600); } catch { }

            foreach (var t in tasks)
            {
                var tr = t as Task<List<Dictionary<string, object>>>;
                if (tr != null && tr.Status == TaskStatus.RanToCompletion && tr.Result != null)
                {
                    all.AddRange(tr.Result);
                }
            }

            all.Sort((a, b) =>
            {
                double sa = a.ContainsKey("_score") ? Convert.ToDouble(a["_score"]) : 0;
                double sb = b.ContainsKey("_score") ? Convert.ToDouble(b["_score"]) : 0;
                return sb.CompareTo(sa);
            });

            if (all.Count > 14) all.RemoveRange(14, all.Count - 14);
            return all;
        }

        private static string NormalizeCompact(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string simp = NativeMethods.ToSimplifiedChinese(s).ToLowerInvariant();
            return Regex.Replace(simp, @"[^\u4e00-\u9fffa-z0-9]", "");
        }

        private static string ExtractCoreSongName(string rawTitle)
        {
            if (string.IsNullOrWhiteSpace(rawTitle)) return "";
            string t = NativeMethods.ToSimplifiedChinese(rawTitle.Normalize(NormalizationForm.FormKC)).Trim();
            t = Regex.Replace(t, @"\s*[-_–—]\s*(YouTube(\s*Music)?|哔哩哔哩|bilibili|Spotify|SoundCloud|汽水音乐|网易云音乐|QQ音乐).*$", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"「.*?」|『.*?』|【.*?】|\[.*?\]|\(.*?\)|（.*?）|《.*?》", " ");
            t = Regex.Replace(t, @"(?i)\b(Official\s*(Music\s*)?Video|Official\s*Audio|Lyrics?\s*Video|Dynamic\s*Lyrics|PinyinLyrics|Vietsub|MV|4K|HD|DJ\s*REMIX|REMIX|DJ)\b|动态歌词|歌词版|纯享版|说唱版|热播版", " ");
            if (t.Contains(" - ") || t.Contains(" – ") || t.Contains(" — "))
            {
                string[] dashParts = Regex.Split(t, @"\s+[-–—]\s+");
                if (dashParts.Length >= 2 && !string.IsNullOrWhiteSpace(dashParts[1]))
                    t = dashParts[1];
            }
            if (Regex.IsMatch(t, @"[\u4e00-\u9fff]"))
            {
                t = Regex.Replace(t, @"\s+[A-Za-zÀ-ỹ]{2,}(?:\s+[A-Za-zÀ-ỹ0-9]+){1,}.*$", "");
            }
            return NormalizeCompact(t);
        }

        private static double ScoreCandidate(string expectedSong, double targetDur, string candTitle, double candDur, double baseBonus, bool strictTitleMatch)
        {
            double score = baseBonus;
            if (!string.IsNullOrEmpty(expectedSong) && expectedSong.Length >= 2)
            {
                string cNorm = NormalizeCompact(candTitle);
                if (!string.IsNullOrEmpty(cNorm))
                {
                    if (cNorm.Contains(expectedSong) || (cNorm.Length >= 2 && expectedSong.Contains(cNorm)))
                    {
                        score += 52;
                    }
                    else
                    {
                        int hit = 0;
                        foreach (char ch in expectedSong)
                            if (cNorm.IndexOf(ch) >= 0) hit++;
                        double ratio = (double)hit / expectedSong.Length;
                        if (ratio >= 0.65) score += 22;
                        else if (strictTitleMatch && ratio < 0.45) score -= 90;
                    }
                }
            }

            if (targetDur > 10 && candDur > 10)
            {
                double diff = Math.Abs(targetDur - candDur);
                if (diff <= 3.5) score += 48;
                else if (diff <= 9.0) score += 26;
                else if (diff <= 20.0) score += 8;
                else if (diff > 35.0) score -= 24;
            }
            return score;
        }

        private static List<Dictionary<string, object>> SearchKugou(string q, string expectedSong, double targetDur, int limit, bool strictTitleMatch)
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                string url = "http://mobilecdn.kugou.com/api/v3/search/song?format=json&page=1&pagesize=" + limit + "&keyword=" + Uri.EscapeDataString(q);
                string json = HttpGet(url, null);
                var root = Json.DeserializeObject(json) as Dictionary<string, object>;
                var data = root != null && root.ContainsKey("data") ? root["data"] as Dictionary<string, object> : null;
                var info = data != null && data.ContainsKey("info") ? data["info"] as object[] : null;
                if (info == null) return list;

                foreach (object o in info)
                {
                    var row = o as Dictionary<string, object>;
                    if (row == null || !row.ContainsKey("hash")) continue;
                    string hash = Convert.ToString(row["hash"]);
                    string songName = row.ContainsKey("songname") ? Convert.ToString(row["songname"]) : "";
                    string singer = row.ContainsKey("singername") ? Convert.ToString(row["singername"]) : "";
                    double dur = row.ContainsKey("duration") ? Convert.ToDouble(row["duration"]) : 0;
                    if (string.IsNullOrEmpty(hash)) continue;

                    var c = new Dictionary<string, object>();
                    c["source"] = "kugou";
                    c["sourceLabel"] = "酷狗";
                    c["title"] = songName;
                    c["artist"] = singer;
                    c["duration"] = Math.Round(dur, 1);
                    c["hash"] = hash;
                    c["_score"] = ScoreCandidate(expectedSong, targetDur, songName, dur, 22, strictTitleMatch);
                    list.Add(c);
                }
            }
            catch { }
            return list;
        }

        private static List<Dictionary<string, object>> SearchNetEase(string q, string expectedSong, double targetDur, int limit, bool strictTitleMatch)
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                string url = "https://music.163.com/api/search/get/web?csrf_token=&type=1&offset=0&total=true&limit=" + limit + "&s=" + Uri.EscapeDataString(q);
                string json = HttpGet(url, "https://music.163.com/");
                var root = Json.DeserializeObject(json) as Dictionary<string, object>;
                var res = root != null && root.ContainsKey("result") ? root["result"] as Dictionary<string, object> : null;
                var songs = res != null && res.ContainsKey("songs") ? res["songs"] as object[] : null;
                if (songs == null) return list;

                foreach (object o in songs)
                {
                    var song = o as Dictionary<string, object>;
                    if (song == null || !song.ContainsKey("id")) continue;
                    string sid = Convert.ToString(song["id"]);
                    string sName = song.ContainsKey("name") ? Convert.ToString(song["name"]) : "";
                    double dur = song.ContainsKey("duration") ? Convert.ToDouble(song["duration"]) / 1000.0 : 0;
                    string artist = "";
                    var artists = song.ContainsKey("artists") ? song["artists"] as object[] : null;
                    if (artists != null && artists.Length > 0)
                    {
                        var a0 = artists[0] as Dictionary<string, object>;
                        if (a0 != null && a0.ContainsKey("name")) artist = Convert.ToString(a0["name"]);
                    }

                    var c = new Dictionary<string, object>();
                    c["source"] = "netease";
                    c["sourceLabel"] = "网易云";
                    c["title"] = sName;
                    c["artist"] = artist;
                    c["duration"] = Math.Round(dur, 1);
                    c["songId"] = sid;
                    c["_score"] = ScoreCandidate(expectedSong, targetDur, sName, dur, 20, strictTitleMatch);
                    list.Add(c);
                }
            }
            catch { }
            return list;
        }

        private static List<Dictionary<string, object>> SearchLrclib(string q, string expectedSong, double targetDur, int limit, bool strictTitleMatch)
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(q);
                string body = HttpGet(url, null);
                var arr = Json.DeserializeObject(body) as object[];
                if (arr == null) return list;
                int count = 0;
                foreach (object o in arr)
                {
                    if (count >= limit) break;
                    var row = o as Dictionary<string, object>;
                    if (row == null || !row.ContainsKey("syncedLyrics") || row["syncedLyrics"] == null) continue;
                    string sl = Convert.ToString(row["syncedLyrics"]);
                    if (CountSyncedLines(sl) < 3) continue;
                    count++;

                    string tName = row.ContainsKey("trackName") ? Convert.ToString(row["trackName"]) : "";
                    double dur = row.ContainsKey("duration") && row["duration"] != null ? Convert.ToDouble(row["duration"]) : 0;
                    var c = new Dictionary<string, object>();
                    c["source"] = "lrclib";
                    c["sourceLabel"] = "LRCLIB";
                    c["title"] = tName;
                    c["artist"] = row.ContainsKey("artistName") ? Convert.ToString(row["artistName"]) : "";
                    c["duration"] = Math.Round(dur, 1);
                    c["syncedLyrics"] = sl;
                    c["_score"] = ScoreCandidate(expectedSong, targetDur, tName, dur, 18, strictTitleMatch);
                    list.Add(c);
                }
            }
            catch { }
            return list;
        }

        public static List<Dictionary<string, object>> DownloadCandidateLines(Dictionary<string, object> cand)
        {
            if (cand == null || !cand.ContainsKey("source")) return new List<Dictionary<string, object>>();
            string src = Convert.ToString(cand["source"]);
            try
            {
                if (src == "kugou" && cand.ContainsKey("hash"))
                {
                    string hash = Convert.ToString(cand["hash"]);
                    double durMs = cand.ContainsKey("duration") ? Convert.ToDouble(cand["duration"]) * 1000.0 : 180000;
                    string kw = string.Format("{0} {1}", cand.ContainsKey("artist") ? cand["artist"] : "", cand.ContainsKey("title") ? cand["title"] : "").Trim();
                    string sUrl = string.Format("http://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword={0}&duration={1:0}&hash={2}", Uri.EscapeDataString(kw), durMs, hash);
                    var sRoot = Json.DeserializeObject(HttpGet(sUrl, null)) as Dictionary<string, object>;
                    var cands = sRoot != null && sRoot.ContainsKey("candidates") ? sRoot["candidates"] as object[] : null;
                    if (cands != null && cands.Length > 0)
                    {
                        var c0 = cands[0] as Dictionary<string, object>;
                        if (c0 != null && c0.ContainsKey("id") && c0.ContainsKey("accesskey"))
                        {
                            string dlUrl = string.Format("http://lyrics.kugou.com/download?ver=1&client=pc&id={0}&accesskey={1}&fmt=lrc&charset=utf8", c0["id"], c0["accesskey"]);
                            var dRoot = Json.DeserializeObject(HttpGet(dlUrl, null)) as Dictionary<string, object>;
                            if (dRoot != null && dRoot.ContainsKey("content"))
                            {
                                byte[] raw = Convert.FromBase64String(Convert.ToString(dRoot["content"]));
                                string lrc = Encoding.UTF8.GetString(raw);
                                return ParseLrcPair(lrc, null);
                            }
                        }
                    }
                }
                else if (src == "netease" && cand.ContainsKey("songId"))
                {
                    string lyrUrl = string.Format("https://music.163.com/api/song/lyric?os=pc&id={0}&lv=-1&kv=-1&tv=-1", cand["songId"]);
                    var lRoot = Json.DeserializeObject(HttpGet(lyrUrl, "https://music.163.com/")) as Dictionary<string, object>;
                    var lrcObj = lRoot != null && lRoot.ContainsKey("lrc") ? lRoot["lrc"] as Dictionary<string, object> : null;
                    var tlrcObj = lRoot != null && lRoot.ContainsKey("tlyric") ? lRoot["tlyric"] as Dictionary<string, object> : null;
                    string lrcText = lrcObj != null && lrcObj.ContainsKey("lyric") ? Convert.ToString(lrcObj["lyric"]) : "";
                    string tlrcText = tlrcObj != null && tlrcObj.ContainsKey("lyric") ? Convert.ToString(tlrcObj["lyric"]) : "";
                    return ParseLrcPair(lrcText, tlrcText);
                }
                else if (src == "lrclib" && cand.ContainsKey("syncedLyrics"))
                {
                    return ParseLrcPair(Convert.ToString(cand["syncedLyrics"]), null);
                }
            }
            catch { }
            return new List<Dictionary<string, object>>();
        }

        public static CachedLyricBundle ApplyAndCacheCandidate(string trackKey, Dictionary<string, object> cand, string cacheDir)
        {
            var bundle = new CachedLyricBundle();
            bundle.Lines = DownloadCandidateLines(cand);
            bundle.Offset = 0.0;
            if (!string.IsNullOrEmpty(trackKey) && bundle.Lines.Count > 0)
            {
                SaveCacheFile(GetCachePath(trackKey, cacheDir), bundle);
            }
            return bundle;
        }

        private static List<string> BuildCleanQueries(string title, string artist)
        {
            string tOrig = (title ?? "").Normalize(NormalizationForm.FormKC).Trim();
            string t = NativeMethods.ToSimplifiedChinese(tOrig);
            string a = NativeMethods.ToSimplifiedChinese((artist ?? "").Normalize(NormalizationForm.FormKC).Trim());

            t = Regex.Replace(t, @"\s*[-_–—]\s*(YouTube(\s*Music)?|哔哩哔哩|bilibili|Spotify|SoundCloud|汽水音乐|网易云音乐|QQ音乐).*$", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\b(Official\s*(Music\s*)?Video|Official\s*Audio|Lyrics?\s*Video|Dynamic\s*Lyrics|PinyinLyrics|Vietsub|Nhạc\s*Hot\s*Tik\s*Tok|MV|4K|HD|Hi-Res|Hot\s*Tik\s*Tok\s*\d*|Tik\s*Tok\s*\d*|Hot\s*TikTok\s*\d*|TikTok\s*\d*|Douyin\s*\d*|China\s*Remix)\b", " ", RegexOptions.IgnoreCase);
            t = t.Replace("♪", " ").Replace("♫", " ");
            a = Regex.Replace(a, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase).Trim();

            // Ignore generic YouTube music channel names when title already contains "Artist - Title"
            bool titleHasArtistDash = t.Contains(" - ") || t.Contains(" – ") || t.Contains(" — ");

            var list = new List<string>();
            Action<string> add = s =>
            {
                if (string.IsNullOrWhiteSpace(s)) return;
                s = Regex.Replace(s, @"「.*?」|『.*?』|【.*?】|\[.*?\]", " ");
                s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '_', '.', '·', '|', '｜', '/');
                if (s.Length >= 2 && !list.Contains(s)) list.Add(s);
            };

            // Only split on bilingual separators ("｜", "|", or " / " with spaces), NEVER bare "/" inside "果妹/傲七爷/Aioz"
            string[] rawSegs = Regex.Split(t, @"[｜|]|\s+/\s+");
            var orderedSegs = new List<string>();
            foreach (string seg in rawSegs)
                if (Regex.IsMatch(seg, @"[\u4e00-\u9fff]")) orderedSegs.Add(seg.Trim());
            foreach (string seg in rawSegs)
            {
                string st = seg.Trim();
                if (!string.IsNullOrEmpty(st) && !orderedSegs.Contains(st)) orderedSegs.Add(st);
            }

            bool isDjOrRemix = Regex.IsMatch(t, @"(?i)\b(dj|remix)\b|DJ版|慢摇|卡点");

            foreach (string seg in orderedSegs)
            {
                if (string.IsNullOrWhiteSpace(seg)) continue;
                string strippedQuotes = Regex.Replace(seg, @"「.*?」|『.*?』|【.*?】|动态歌词|歌词版", " ").Trim();
                if (Regex.IsMatch(strippedQuotes, @"[\u4e00-\u9fff]"))
                {
                    strippedQuotes = Regex.Replace(strippedQuotes, @"\s+[A-Za-zÀ-ỹ]{2,}(?:\s+[A-Za-zÀ-ỹ0-9\(\)]+){2,}.*$", "").Trim();
                }
                strippedQuotes = strippedQuotes.Replace('/', ' ').Replace('、', ' ');
                string noBr = Regex.Replace(strippedQuotes, @"[\(\（\[【《].*?[\)\）\]】》]", " ").Trim();

                if (strippedQuotes.Contains("-"))
                {
                    string[] parts = Regex.Split(strippedQuotes, @"\s*[-–—]\s*", RegexOptions.None);
                    if (parts.Length >= 2)
                    {
                        string singerPart = parts[0].Trim();
                        string songFull = parts[1].Trim();
                        string songNoBr = Regex.Replace(songFull, @"[\(\（\[【《].*?[\)\）\]】》]", " ").Trim();
                        add(songFull + " " + singerPart);
                        add(songNoBr + " " + singerPart);
                        add(songFull);
                        add(songNoBr);
                    }
                }

                add(strippedQuotes);
                add(noBr);
                if (!titleHasArtistDash && !string.IsNullOrEmpty(a) && strippedQuotes.IndexOf(a, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    add(noBr + " " + a);
                }
                if (isDjOrRemix && Regex.IsMatch(noBr, @"[\u4e00-\u9fff]") && !Regex.IsMatch(noBr, @"(?i)dj|remix"))
                {
                    add(noBr + " DJ");
                }
                string core = Regex.Replace(noBr, @"(?i)\s*(dj|remix|版|慢摇|弹鼓|卡点).*$", "").Trim();
                add(core);
                // Fallback for mashup titles like "莫问归期 X 辞九门回忆" or "明天过后 + 大眠"
                if (Regex.IsMatch(core, @"\s+[xX×\+]\s+"))
                {
                    foreach (string subSong in Regex.Split(core, @"\s+[xX×\+]\s+"))
                        add(subSong.Trim());
                }
            }

            return list;
        }

        private static string HttpGet(string url, string referer)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 3800;
            req.ReadWriteTimeout = 3800;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static int CountSyncedLines(string lrc)
        {
            if (string.IsNullOrEmpty(lrc)) return 0;
            return Regex.Matches(lrc, @"\[\d{2}:\d{2}").Count;
        }

        private static List<Dictionary<string, object>> ParseLrcPair(string mainLrc, string subLrc)
        {
            var result = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(mainLrc)) return result;

            var subMap = ParseSingleLrc(subLrc);
            var mainList = ParseSingleLrcList(mainLrc);

            foreach (var kv in mainList)
            {
                string sub = null;
                foreach (var skv in subMap)
                {
                    if (Math.Abs(skv.Key - kv.Key) <= 0.45)
                    {
                        sub = skv.Value;
                        break;
                    }
                }
                var row = new Dictionary<string, object>();
                row["t"] = Math.Round(kv.Key, 2);
                row["text"] = kv.Value;
                if (!string.IsNullOrEmpty(sub) && sub != kv.Value) row["sub"] = sub;
                result.Add(row);
            }
            return result;
        }

        private static Dictionary<double, string> ParseSingleLrc(string lrc)
        {
            var map = new Dictionary<double, string>();
            foreach (var kv in ParseSingleLrcList(lrc))
                if (!map.ContainsKey(kv.Key)) map[kv.Key] = kv.Value;
            return map;
        }

        private static List<KeyValuePair<double, string>> ParseSingleLrcList(string lrc)
        {
            var list = new List<KeyValuePair<double, string>>();
            if (string.IsNullOrEmpty(lrc)) return list;
            var rx = new Regex(@"\[(\d{2,3}):(\d{2})(?:[\.:](\d{1,3}))?\]");
            string[] lines = lrc.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                var matches = rx.Matches(line);
                if (matches.Count == 0) continue;
                string content = rx.Replace(line, "").Trim();
                if (string.IsNullOrEmpty(content) || content == "//") continue;
                foreach (Match m in matches)
                {
                    int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    double ms = 0;
                    if (m.Groups[3].Success) ms = double.Parse("0." + m.Groups[3].Value, CultureInfo.InvariantCulture);
                    list.Add(new KeyValuePair<double, string>(min * 60.0 + sec + ms, content));
                }
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list;
        }

        private static string ComputeHash(string input)
        {
            using (var sha = SHA1.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                var sb = new StringBuilder(24);
                for (int i = 0; i < 10; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
    #endregion

    #region Settings Store & Startup Helper
    internal sealed class IslandSettings
    {
        public string Theme = "dark";
        public bool Pinned = false;
        public bool BrowserOnly = true;
        public double? PosX = null;
        public double? PosY = null;

        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static IslandSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var d = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                    if (d != null)
                    {
                        var s = new IslandSettings();
                        if (d.ContainsKey("Theme") && d["Theme"] != null) s.Theme = Convert.ToString(d["Theme"]);
                        if (d.ContainsKey("Pinned") && d["Pinned"] != null) s.Pinned = Convert.ToBoolean(d["Pinned"]);
                        if (d.ContainsKey("BrowserOnly") && d["BrowserOnly"] != null) s.BrowserOnly = Convert.ToBoolean(d["BrowserOnly"]);
                        if (d.ContainsKey("PosX") && d["PosX"] != null) s.PosX = Convert.ToDouble(d["PosX"]);
                        if (d.ContainsKey("PosY") && d["PosY"] != null) s.PosY = Convert.ToDouble(d["PosY"]);
                        return s;
                    }
                }
            }
            catch { }
            return new IslandSettings();
        }

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var d = new Dictionary<string, object>();
                d["Theme"] = Theme;
                d["Pinned"] = Pinned;
                d["BrowserOnly"] = BrowserOnly;
                d["PosX"] = PosX;
                d["PosY"] = PosY;
                File.WriteAllText(path, Json.Serialize(d), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    internal static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "WebMusicIsland";

        public static bool IsEnabled()
        {
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(RunKey, false))
                    return rk != null && rk.GetValue(ValueName) != null;
            }
            catch { return false; }
        }

        public static void SetEnabled(bool enable, string exePath)
        {
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (rk == null) return;
                    if (!enable) rk.DeleteValue(ValueName, false);
                    else rk.SetValue(ValueName, string.Format("\"{0}\"", exePath));
                }
            }
            catch { }
        }
    }
    #endregion

    #region Main Floating Dynamic Island Window (Off-UI-Thread Polling + Native Win32 Drag)
    internal sealed class IslandWindow : Window
    {
        private readonly string _appDataDir;
        private readonly string _settingsPath;
        private readonly string _lyricsCacheDir;
        private readonly string _uiDir;
        private IslandSettings _settings;

        private readonly WebView2CompositionControl _webView;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        private IntPtr _hwnd = IntPtr.Zero;
        private volatile bool _uiReady = false;
        private volatile bool _closing = false;
        private bool _isTransparentClickThrough = true;
        private bool _keyboardFocusEnabled = false;
        private double _dpiScaleX = 1.0, _dpiScaleY = 1.0;

        // Hit-box in WPF DIPs
        private double _hitX = 0, _hitY = 0, _hitW = 0, _hitH = 0;

        // Native physical-pixel drag state (zero WPF layout overhead!)
        private bool _isDragging = false;
        private NativeMethods.POINT _dragStartCursor;
        private int _dragStartPhysX, _dragStartPhysY;

        // Background SMTC worker state
        private GlobalSystemMediaTransportControlsSessionManager _smtcMgr;
        private volatile GlobalSystemMediaTransportControlsSession _activeSession;
        private string _lastTrackKey = "";
        private string _lastCoverKey = "";
        private string _cachedCoverDataUrl = "";
        private volatile string _lastSourceAppId = "";
        private volatile string _lastTitle = "";
        private string _fetchingLyricKey = "";
        private Thread _smtcWorkerThread;

        // Lightweight hit-test timer (16ms, pure cursor vs rect check)
        private readonly DispatcherTimer _hitTestTimer;

        // Tray
        private System.Windows.Forms.NotifyIcon _tray;
        private System.Windows.Forms.ToolStripMenuItem _menuPin;
        private System.Windows.Forms.ToolStripMenuItem _menuBrowserOnly;
        private System.Windows.Forms.ToolStripMenuItem _menuAutostart;
        private IntPtr _trayIconHandle = IntPtr.Zero;

        public IslandWindow(string uiDir)
        {
            _uiDir = uiDir;
            _appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebMusicIsland");
            Directory.CreateDirectory(_appDataDir);
            _settingsPath = Path.Combine(_appDataDir, "settings.json");
            _lyricsCacheDir = Path.Combine(_appDataDir, "LyricsCache");
            _settings = IslandSettings.Load(_settingsPath);

            Title = "Web Music Island";
            Width = 444;
            Height = 368;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;

            ApplyInitialPosition();

            _webView = new WebView2CompositionControl
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                DefaultBackgroundColor = System.Drawing.Color.Transparent
            };
            Content = _webView;

            SetupTrayIcon();

            _hitTestTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            _hitTestTimer.Tick += OnHitTestAndDragTick;

            Loaded += OnWindowLoaded;
            Deactivated += OnWindowDeactivated;
            Closed += OnWindowClosed;
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (_keyboardFocusEnabled)
            {
                SetKeyboardInputMode(false);
                SendToUi(new Dictionary<string, object> { { "type", "windowDeactivated" } });
            }
        }

        private void ApplyInitialPosition()
        {
            if (_settings.PosX.HasValue && _settings.PosY.HasValue)
            {
                // Support multi-monitor virtual desktop bounds (e.g. primary + secondary monitor)
                double vx = SystemParameters.VirtualScreenLeft;
                double vy = SystemParameters.VirtualScreenTop;
                double vr = vx + SystemParameters.VirtualScreenWidth;
                double vb = vy + SystemParameters.VirtualScreenHeight;
                Left = Math.Max(vx - 40, Math.Min(vr - Width + 40, _settings.PosX.Value));
                Top = Math.Max(vy - 6, Math.Min(vb - 60, _settings.PosY.Value));
            }
            else
            {
                ResetPositionToTopCenter();
            }
        }

        private void ResetPositionToTopCenter()
        {
            var wa = SystemParameters.WorkArea;
            Left = Math.Round(wa.Left + (wa.Width - Width) / 2.0);
            Top = Math.Round(wa.Top + 6);
            _settings.PosX = Left;
            _settings.PosY = Top;
            _settings.Save(_settingsPath);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            RefreshDpiScale();
            int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
            _isTransparentClickThrough = true;

            HwndSource src = HwndSource.FromHwnd(_hwnd);
            if (src != null) src.AddHook(WndProc);
        }

        private void RefreshDpiScale()
        {
            PresentationSource ps = PresentationSource.FromVisual(this);
            if (ps != null && ps.CompositionTarget != null)
            {
                _dpiScaleX = ps.CompositionTarget.TransformToDevice.M11;
                _dpiScaleY = ps.CompositionTarget.TransformToDevice.M22;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            const int MA_NOACTIVATE = 3;
            const int WM_DPICHANGED = 0x02E0;
            if (msg == WM_MOUSEACTIVATE && !_keyboardFocusEnabled)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            if (msg == WM_DPICHANGED)
            {
                RefreshDpiScale();
            }
            return IntPtr.Zero;
        }

        private void SetKeyboardInputMode(bool enableFocus)
        {
            if (_hwnd == IntPtr.Zero || _keyboardFocusEnabled == enableFocus) return;
            _keyboardFocusEnabled = enableFocus;
            int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            if (enableFocus)
            {
                ex &= ~NativeMethods.WS_EX_NOACTIVATE;
                ex &= ~NativeMethods.WS_EX_TRANSPARENT;
                _isTransparentClickThrough = false;
                NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
                NativeMethods.SetForegroundWindow(_hwnd);
                Activate();
                _webView.Focus();
            }
            else
            {
                ex |= NativeMethods.WS_EX_NOACTIVATE;
                NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
            }
        }

        private async void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_hwnd != IntPtr.Zero)
                    NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);

                string userData = Path.Combine(_appDataDir, "WebView2Data");
                var opts = new CoreWebView2EnvironmentOptions("--disable-renderer-backgrounding --enable-gpu-rasterization");
                var env = await CoreWebView2Environment.CreateAsync(null, userData, opts);
                await _webView.EnsureCoreWebView2Async(env);

                var settings = _webView.CoreWebView2.Settings;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreDevToolsEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.IsZoomControlEnabled = false;

                _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "island.local", _uiDir, CoreWebView2HostResourceAccessKind.Allow);
                _webView.CoreWebView2.Navigate("https://island.local/index.html");
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(_appDataDir, "last-error.log"), ex.ToString(), Encoding.UTF8); } catch { }
            }

            _hitTestTimer.Start();

            // Dedicated background MTA worker for SMTC + CoreAudio polling (ZERO UI thread stalls!)
            _smtcWorkerThread = new Thread(SmtcBackgroundLoop)
            {
                Name = "WebMusicIslandSmtcWorker",
                IsBackground = true
            };
            _smtcWorkerThread.SetApartmentState(ApartmentState.MTA);
            _smtcWorkerThread.Start();
        }

        private void OnHitTestAndDragTick(object sender, EventArgs e)
        {
            if (_hwnd == IntPtr.Zero) return;

            NativeMethods.POINT pt;
            if (!NativeMethods.GetCursorPos(out pt)) return;

            if (_isDragging)
            {
                if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) == 0)
                {
                    _isDragging = false;
                    NativeMethods.RECT finalRc;
                    if (NativeMethods.GetWindowRect(_hwnd, out finalRc))
                    {
                        double dipL = finalRc.Left / _dpiScaleX;
                        double dipT = finalRc.Top / _dpiScaleY;
                        var wa = SystemParameters.WorkArea;
                        if (Math.Abs(dipT - (wa.Top + 6)) < 14) dipT = wa.Top + 6;
                        double centerLeft = wa.Left + (wa.Width - Width) / 2.0;
                        if (Math.Abs(dipL - centerLeft) < 16) dipL = Math.Round(centerLeft);

                        Left = dipL;
                        Top = dipT;
                        _settings.PosX = dipL;
                        _settings.PosY = dipT;
                        ThreadPool.QueueUserWorkItem(_ => _settings.Save(_settingsPath));
                    }
                }
                else
                {
                    int newPhysX = _dragStartPhysX + (pt.X - _dragStartCursor.X);
                    int newPhysY = _dragStartPhysY + (pt.Y - _dragStartCursor.Y);
                    NativeMethods.SetWindowPos(
                        _hwnd, IntPtr.Zero, newPhysX, newPhysY, 0, 0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                }
                return;
            }

            // Always maintain physical click-through outside the active island hit-box, even while search drawer is open
            bool inside = false;
            if (_hitW > 0 && _hitH > 0)
            {
                NativeMethods.RECT wr;
                if (NativeMethods.GetWindowRect(_hwnd, out wr))
                {
                    double localDipX = (pt.X - wr.Left) / _dpiScaleX;
                    double localDipY = (pt.Y - wr.Top) / _dpiScaleY;
                    inside = localDipX >= _hitX && localDipX <= (_hitX + _hitW) &&
                             localDipY >= _hitY && localDipY <= (_hitY + _hitH);
                }
            }

            bool wantClickThrough = !inside;
            if (wantClickThrough != _isTransparentClickThrough)
            {
                int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
                if (wantClickThrough) ex |= NativeMethods.WS_EX_TRANSPARENT;
                else ex &= ~NativeMethods.WS_EX_TRANSPARENT;
                NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
                _isTransparentClickThrough = wantClickThrough;
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var msg = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (msg == null || !msg.ContainsKey("type")) return;
                string type = Convert.ToString(msg["type"]);

                if (type == "uiReady")
                {
                    _uiReady = true;
                    SendToUi(new Dictionary<string, object>
                    {
                        { "type", "prefs" },
                        { "theme", _settings.Theme },
                        { "pinned", _settings.Pinned }
                    });
                }
                else if (type == "hitRect")
                {
                    _hitX = Convert.ToDouble(msg["x"]);
                    _hitY = Convert.ToDouble(msg["y"]);
                    _hitW = Convert.ToDouble(msg["w"]);
                    _hitH = Convert.ToDouble(msg["h"]);
                }
                else if (type == "startDrag")
                {
                    NativeMethods.POINT pt;
                    NativeMethods.RECT wr;
                    if (NativeMethods.GetCursorPos(out pt) && NativeMethods.GetWindowRect(_hwnd, out wr))
                    {
                        _dragStartCursor = pt;
                        _dragStartPhysX = wr.Left;
                        _dragStartPhysY = wr.Top;
                        _isDragging = true;
                    }
                }
                else if (type == "setKeyboardFocus")
                {
                    bool focus = msg.ContainsKey("focus") && Convert.ToBoolean(msg["focus"]);
                    SetKeyboardInputMode(focus);
                }
                else if (type == "playPause")
                {
                    var s = _activeSession;
                    if (s != null) Task.Run(() => WinRtAsync.AsTask(s.TryTogglePlayPauseAsync()));
                }
                else if (type == "prev")
                {
                    var s = _activeSession;
                    if (s != null) Task.Run(() => WinRtAsync.AsTask(s.TrySkipPreviousAsync()));
                }
                else if (type == "next")
                {
                    var s = _activeSession;
                    if (s != null) Task.Run(() => WinRtAsync.AsTask(s.TrySkipNextAsync()));
                }
                else if (type == "seek" && msg.ContainsKey("seconds"))
                {
                    var s = _activeSession;
                    double sec = Convert.ToDouble(msg["seconds"]);
                    long ticks = (long)Math.Max(0, sec * 10000000.0);
                    if (s != null) Task.Run(() => WinRtAsync.AsTask(s.TryChangePlaybackPositionAsync(ticks)));
                }
                else if (type == "volumeDelta" && msg.ContainsKey("delta"))
                {
                    int delta = Convert.ToInt32(msg["delta"]);
                    ThreadPool.QueueUserWorkItem(_ => SystemVolumeHelper.AdjustDelta(delta));
                }
                else if (type == "setVolume" && msg.ContainsKey("percent"))
                {
                    int pct = Convert.ToInt32(msg["percent"]);
                    ThreadPool.QueueUserWorkItem(_ => SystemVolumeHelper.SetVolume(pct));
                }
                else if (type == "toggleMute")
                {
                    ThreadPool.QueueUserWorkItem(_ => SystemVolumeHelper.ToggleMute());
                }
                else if (type == "jumpToBrowser")
                {
                    ThreadPool.QueueUserWorkItem(_ => JumpToSourceBrowserWindow());
                }
                else if (type == "searchLyrics" && msg.ContainsKey("query"))
                {
                    string q = Convert.ToString(msg["query"]);
                    double dur = msg.ContainsKey("duration") ? Convert.ToDouble(msg["duration"]) : 0;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        var cands = LyricsFetcher.SearchCandidates(q, dur, 5);
                        PostPayloadFromWorker(new Dictionary<string, object>
                        {
                            { "type", "searchResults" },
                            { "candidates", cands }
                        });
                    });
                }
                else if (type == "applyLyricCandidate" && msg.ContainsKey("candidate"))
                {
                    string tk = msg.ContainsKey("trackKey") ? Convert.ToString(msg["trackKey"]) : _lastTrackKey;
                    var cand = msg["candidate"] as Dictionary<string, object>;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        var bundle = LyricsFetcher.ApplyAndCacheCandidate(tk, cand, _lyricsCacheDir);
                        PostPayloadFromWorker(new Dictionary<string, object>
                        {
                            { "type", "lyrics" },
                            { "trackKey", tk },
                            { "lines", bundle.Lines },
                            { "offset", bundle.Offset }
                        });
                    });
                }
                else if (type == "saveLyricOffset" && msg.ContainsKey("trackKey") && msg.ContainsKey("offset"))
                {
                    string tk = Convert.ToString(msg["trackKey"]);
                    double off = Convert.ToDouble(msg["offset"]);
                    ThreadPool.QueueUserWorkItem(_ => LyricsFetcher.SaveOffset(tk, off, _lyricsCacheDir));
                }
                else if (type == "savePrefs")
                {
                    if (msg.ContainsKey("theme") && msg["theme"] != null) _settings.Theme = Convert.ToString(msg["theme"]);
                    if (msg.ContainsKey("pinned") && msg["pinned"] != null) _settings.Pinned = Convert.ToBoolean(msg["pinned"]);
                    if (_menuPin != null) _menuPin.Checked = _settings.Pinned;
                    ThreadPool.QueueUserWorkItem(_ => _settings.Save(_settingsPath));
                }
            }
            catch { }
        }

        private static bool IsBrowserAppId(string appId, out string label)
        {
            label = "Web";
            if (string.IsNullOrEmpty(appId)) return false;
            string low = appId.ToLowerInvariant();
            if (low.Contains("t3code") || low.Contains("t3tools") || low.Contains("vscode") || low.Contains("wechat"))
                return false;

            if (low.Contains("ego")) { label = "ego"; return true; }
            if (low.Contains("chrome")) { label = "Chrome"; return true; }
            if (low.Contains("msedge") || low.Contains("edge")) { label = "Edge"; return true; }
            if (low.Contains("firefox") || low.Contains("308046b0af4a39cb")) { label = "Firefox"; return true; }
            if (low.Contains("brave")) { label = "Brave"; return true; }
            if (low.Contains("vivaldi")) { label = "Vivaldi"; return true; }
            if (low.Contains("opera")) { label = "Opera"; return true; }
            if (low.Contains("arc")) { label = "Arc"; return true; }
            if (low.Contains("zen")) { label = "Zen"; return true; }
            return false;
        }

        // Runs 100% on dedicated background MTA thread — UI thread never waits on WinRT / IPC / Disk!
        private void SmtcBackgroundLoop()
        {
            int tick = 0;
            bool lastHadSession = false;
            bool lastPlaying = false;
            string lastSentTrack = "";
            double lastSentPos = -999;
            DateTime lastSentUtc = DateTime.MinValue;
            int lastSentVol = -1;
            bool lastSentMuted = false;

            while (!_closing)
            {
                Thread.Sleep(450);
                if (_closing || !_uiReady) continue;
                tick++;

                try
                {
                    if (_smtcMgr == null)
                        _smtcMgr = WinRtAsync.AsTask(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetAwaiter().GetResult();
                    if (_smtcMgr == null) continue;

                    var sessions = _smtcMgr.GetSessions();
                    GlobalSystemMediaTransportControlsSession chosen = null;
                    string chosenLabel = "Web";

                    foreach (var s in sessions)
                    {
                        string appId = s.SourceAppUserModelId ?? "";
                        string lbl;
                        bool isBrowser = IsBrowserAppId(appId, out lbl);
                        if (_settings.BrowserOnly && !isBrowser) continue;
                        if (!isBrowser) lbl = appId;

                        var pInfo = s.GetPlaybackInfo();
                        bool isPlaying = pInfo != null && pInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        var sTl = s.GetTimelineProperties();
                        double sDur = sTl != null ? sTl.EndTime.TotalSeconds : 0;
                        if (!isPlaying && sDur > 0 && sDur < 8.0) continue;

                        if (isPlaying)
                        {
                            chosen = s;
                            chosenLabel = lbl;
                            break;
                        }
                        if (chosen == null)
                        {
                            chosen = s;
                            chosenLabel = lbl;
                        }
                    }

                    if (chosen == null)
                    {
                        _activeSession = null;
                        _lastTrackKey = "";
                        if (lastHadSession)
                        {
                            lastHadSession = false;
                            PostPayloadFromWorker(new Dictionary<string, object> { { "type", "media" }, { "hasSession", false } });
                        }
                        continue;
                    }

                    _activeSession = chosen;
                    _lastSourceAppId = chosen.SourceAppUserModelId ?? "";

                    var info = chosen.GetPlaybackInfo();
                    bool playing = info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    var props = WinRtAsync.AsTask(chosen.TryGetMediaPropertiesAsync()).GetAwaiter().GetResult();
                    string title = props != null ? (props.Title ?? "") : "";
                    string artist = props != null ? (props.Artist ?? "") : "";

                    if ((string.IsNullOrWhiteSpace(title) || title.EndsWith("- ComfyUI", StringComparison.OrdinalIgnoreCase)) && !playing)
                    {
                        if (lastHadSession)
                        {
                            lastHadSession = false;
                            PostPayloadFromWorker(new Dictionary<string, object> { { "type", "media" }, { "hasSession", false } });
                        }
                        continue;
                    }

                    _lastTitle = title;
                    var tl = chosen.GetTimelineProperties();
                    double duration = tl != null ? Math.Max(0, tl.EndTime.TotalSeconds) : 0;
                    double pos = tl != null ? Math.Max(0, tl.Position.TotalSeconds) : 0;
                    if (playing && tl != null && tl.LastUpdatedTime.Year > 2020)
                    {
                        double elapsed = (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalSeconds;
                        if (elapsed >= 0 && elapsed < 7200) pos += elapsed;
                    }
                    if (duration > 0 && pos > duration) pos = duration;

                    string trackKey = string.Format("{0}|{1}", title, artist);
                    if (trackKey != _lastCoverKey)
                    {
                        _lastCoverKey = trackKey;
                        _cachedCoverDataUrl = ReadThumbnailDataUrlAsync(props != null ? props.Thumbnail : null).GetAwaiter().GetResult();
                    }

                    int vol; bool muted;
                    SystemVolumeHelper.ReadVolume(out vol, out muted);

                    // Only send WebView2 IPC when state/volume/seek actually drifted or every 2.5s (avoids pointless IPC churn!)
                    double expectedPos = lastPlaying ? lastSentPos + (DateTime.UtcNow - lastSentUtc).TotalSeconds : lastSentPos;
                    bool posDrifted = Math.Abs(pos - expectedPos) > 0.65;
                    bool stateChanged = !lastHadSession || playing != lastPlaying || trackKey != lastSentTrack || vol != lastSentVol || muted != lastSentMuted;

                    if (stateChanged || posDrifted || (DateTime.UtcNow - lastSentUtc).TotalSeconds >= 2.5)
                    {
                        lastHadSession = true;
                        lastPlaying = playing;
                        lastSentTrack = trackKey;
                        lastSentPos = pos;
                        lastSentUtc = DateTime.UtcNow;
                        lastSentVol = vol;
                        lastSentMuted = muted;

                        PostPayloadFromWorker(new Dictionary<string, object>
                        {
                            { "type", "media" },
                            { "hasSession", true },
                            { "playing", playing },
                            { "title", title },
                            { "artist", artist },
                            { "suggestedQuery", LyricsFetcher.GetSuggestedSearchQuery(title, artist) },
                            { "sourceLabel", chosenLabel },
                            { "trackKey", trackKey },
                            { "position", Math.Round(pos, 2) },
                            { "duration", Math.Round(duration, 2) },
                            { "coverDataUrl", _cachedCoverDataUrl },
                            { "volume", vol },
                            { "muted", muted }
                        });
                    }

                    if (trackKey != _lastTrackKey && !string.IsNullOrWhiteSpace(title))
                    {
                        _lastTrackKey = trackKey;
                        TriggerLyricsLookup(trackKey, title, artist, duration);
                    }

                    if (tick % 10 == 1)
                    {
                        try
                        {
                            File.WriteAllText(Path.Combine(_appDataDir, "live-status.json"), _json.Serialize(new Dictionary<string, object>
                            {
                                { "windowVisible", _hwnd != IntPtr.Zero && NativeMethods.IsWindowVisible(_hwnd) },
                                { "uiReady", _uiReady },
                                { "playing", playing },
                                { "source", chosenLabel },
                                { "title", title },
                                { "artist", artist },
                                { "pos", Math.Round(pos, 1) },
                                { "duration", Math.Round(duration, 1) },
                                { "hasCover", !string.IsNullOrEmpty(_cachedCoverDataUrl) },
                                { "hitW", _hitW },
                                { "hitH", _hitH }
                            }), new UTF8Encoding(false));
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private void PostPayloadFromWorker(Dictionary<string, object> payload)
        {
            if (_closing || !_uiReady) return;
            string serialized = _json.Serialize(payload);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_closing && _uiReady && _webView.CoreWebView2 != null)
                {
                    try { _webView.CoreWebView2.PostWebMessageAsJson(serialized); } catch { }
                }
            }));
        }

        private void TriggerLyricsLookup(string trackKey, string title, string artist, double duration)
        {
            if (_fetchingLyricKey == trackKey) return;
            _fetchingLyricKey = trackKey;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var bundle = LyricsFetcher.FetchAutoSyncedLyrics(trackKey, title, artist, duration, _lyricsCacheDir);
                PostPayloadFromWorker(new Dictionary<string, object>
                {
                    { "type", "lyrics" },
                    { "trackKey", trackKey },
                    { "lines", bundle.Lines },
                    { "offset", bundle.Offset }
                });
            });
        }

        private static async Task<string> ReadThumbnailDataUrlAsync(IRandomAccessStreamReference thumbRef)
        {
            if (thumbRef == null) return "";
            try
            {
                using (IRandomAccessStreamWithContentType stream = await WinRtAsync.AsTask(thumbRef.OpenReadAsync()))
                {
                    uint size = (uint)stream.Size;
                    if (size == 0 || size > 4 * 1024 * 1024) return "";
                    var buffer = new Windows.Storage.Streams.Buffer(size);
                    IBuffer readBuf = await WinRtAsync.AsTaskProgress<IBuffer, uint>(stream.ReadAsync(buffer, size, InputStreamOptions.None));
                    DataReader reader = DataReader.FromBuffer(readBuf);
                    byte[] bytes = new byte[size];
                    reader.ReadBytes(bytes);
                    string mime = !string.IsNullOrEmpty(stream.ContentType) ? stream.ContentType : "image/jpeg";
                    return string.Format("data:{0};base64,{1}", mime, Convert.ToBase64String(bytes));
                }
            }
            catch { return ""; }
        }

        private void JumpToSourceBrowserWindow()
        {
            try
            {
                string low = (_lastSourceAppId ?? "").ToLowerInvariant();
                string targetProc = "chrome";
                if (low.Contains("ego")) targetProc = "ego";
                else if (low.Contains("msedge") || low.Contains("edge")) targetProc = "msedge";
                else if (low.Contains("firefox")) targetProc = "firefox";
                else if (low.Contains("brave")) targetProc = "brave";
                else if (low.Contains("opera")) targetProc = "opera";
                else if (low.Contains("vivaldi")) targetProc = "vivaldi";

                var pids = new HashSet<uint>();
                foreach (var p in Process.GetProcessesByName(targetProc)) pids.Add((uint)p.Id);
                if (pids.Count == 0) return;

                IntPtr exactMatch = IntPtr.Zero;
                IntPtr firstBrowserWnd = IntPtr.Zero;
                string curTitle = _lastTitle;
                string titleProbe = !string.IsNullOrEmpty(curTitle) && curTitle.Length > 5 ? curTitle.Substring(0, 5) : curTitle;

                NativeMethods.EnumWindows((hWnd, lParam) =>
                {
                    if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                    if ((NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;
                    if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero) return true;
                    uint pid;
                    NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                    if (!pids.Contains(pid)) return true;

                    NativeMethods.RECT rc;
                    if (!NativeMethods.GetWindowRect(hWnd, out rc) || (rc.Right - rc.Left) < 240 || (rc.Bottom - rc.Top) < 160) return true;

                    var sb = new StringBuilder(512);
                    NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                    string wTitle = sb.ToString();
                    if (string.IsNullOrWhiteSpace(wTitle)) return true;

                    if (firstBrowserWnd == IntPtr.Zero) firstBrowserWnd = hWnd;
                    if (!string.IsNullOrEmpty(titleProbe) && wTitle.IndexOf(titleProbe, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        exactMatch = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                IntPtr target = exactMatch != IntPtr.Zero ? exactMatch : firstBrowserWnd;
                if (target != IntPtr.Zero)
                {
                    if (NativeMethods.IsIconic(target)) NativeMethods.ShowWindow(target, NativeMethods.SW_RESTORE);
                    NativeMethods.SwitchToThisWindow(target, true);
                    NativeMethods.SetForegroundWindow(target);
                }
            }
            catch { }
        }

        private void SendToUi(Dictionary<string, object> payload)
        {
            if (!_uiReady || _webView.CoreWebView2 == null) return;
            try { _webView.CoreWebView2.PostWebMessageAsJson(_json.Serialize(payload)); } catch { }
        }

        private void SetupTrayIcon()
        {
            var bmp = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(18, 22, 32)))
                    g.FillEllipse(bg, 1, 1, 30, 30);
                using (var rim = new System.Drawing.Pen(System.Drawing.Color.FromArgb(96, 165, 250), 2.2f))
                    g.DrawEllipse(rim, 2, 2, 28, 28);
                using (var note = new System.Drawing.Pen(System.Drawing.Color.White, 2.4f))
                {
                    g.DrawLine(note, 13, 21, 13, 10);
                    g.DrawLine(note, 21, 19, 21, 8);
                    g.DrawLine(note, 13, 10, 21, 8);
                }
                using (var dot = new System.Drawing.SolidBrush(System.Drawing.Color.White))
                {
                    g.FillEllipse(dot, 8, 18, 6, 5);
                    g.FillEllipse(dot, 16, 16, 6, 5);
                }
            }
            _trayIconHandle = bmp.GetHicon();
            bmp.Dispose();

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("跳回播放音乐的浏览器窗口", null, (s, e) => ThreadPool.QueueUserWorkItem(_ => JumpToSourceBrowserWindow()));
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            menu.Items.Add("主题：Apple 液态暗黑", null, (s, e) => SwitchThemeFromTray("dark"));
            menu.Items.Add("主题：冰晶浅色毛玻璃", null, (s, e) => SwitchThemeFromTray("light"));
            menu.Items.Add("主题：星尘黑胶唱机", null, (s, e) => SwitchThemeFromTray("vinyl"));
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            _menuPin = new System.Windows.Forms.ToolStripMenuItem("固定展开模式（不自动收窄）", null, (s, e) =>
            {
                _settings.Pinned = !_settings.Pinned;
                _menuPin.Checked = _settings.Pinned;
                _settings.Save(_settingsPath);
                SendToUi(new Dictionary<string, object> { { "type", "prefs" }, { "theme", _settings.Theme }, { "pinned", _settings.Pinned } });
            }) { Checked = _settings.Pinned };
            menu.Items.Add(_menuPin);

            _menuBrowserOnly = new System.Windows.Forms.ToolStripMenuItem("仅识别网页浏览器播放", null, (s, e) =>
            {
                _settings.BrowserOnly = !_settings.BrowserOnly;
                _menuBrowserOnly.Checked = _settings.BrowserOnly;
                _settings.Save(_settingsPath);
            }) { Checked = _settings.BrowserOnly };
            menu.Items.Add(_menuBrowserOnly);

            _menuAutostart = new System.Windows.Forms.ToolStripMenuItem("开机后台静默自启", null, (s, e) =>
            {
                bool next = !StartupManager.IsEnabled();
                StartupManager.SetEnabled(next, Assembly.GetExecutingAssembly().Location);
                _menuAutostart.Checked = StartupManager.IsEnabled();
            }) { Checked = StartupManager.IsEnabled() };
            menu.Items.Add(_menuAutostart);

            menu.Items.Add("重置悬浮窗到屏幕顶部居中", null, (s, e) => ResetPositionToTopCenter());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("退出网页音乐悬浮窗", null, (s, e) => Close());

            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = System.Drawing.Icon.FromHandle(_trayIconHandle),
                Text = "网页音乐灵动岛悬浮窗 (Web Music Island)",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => ThreadPool.QueueUserWorkItem(_ => JumpToSourceBrowserWindow());
        }

        private void SwitchThemeFromTray(string theme)
        {
            _settings.Theme = theme;
            _settings.Save(_settingsPath);
            SendToUi(new Dictionary<string, object> { { "type", "prefs" }, { "theme", _settings.Theme }, { "pinned", _settings.Pinned } });
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            _closing = true;
            _hitTestTimer.Stop();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            if (_trayIconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_trayIconHandle);
                _trayIconHandle = IntPtr.Zero;
            }
            Application.Current.Shutdown();
        }
    }
    #endregion

    internal static class Program
    {
        private const string MutexName = @"Local\WebMusicIsland_Singleton_v1";
        private const string StopEventName = @"Local\WebMusicIsland_Stop_v1";

        [STAThread]
        public static int Main(string[] args)
        {
            NativeMethods.EnablePerMonitorDpiV2();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string projectDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
            string uiDir = Path.Combine(projectDir, "ui");
            if (!Directory.Exists(uiDir)) uiDir = Path.Combine(baseDir, "ui");

            if (args != null && args.Length > 0)
            {
                if (args[0] == "--stop")
                {
                    try
                    {
                        using (var ev = EventWaitHandle.OpenExisting(StopEventName)) ev.Set();
                    }
                    catch { }
                    return 0;
                }
                if (args[0] == "--enable-autostart")
                {
                    StartupManager.SetEnabled(true, Assembly.GetExecutingAssembly().Location);
                    return 0;
                }
                if (args[0] == "--disable-autostart")
                {
                    StartupManager.SetEnabled(false, Assembly.GetExecutingAssembly().Location);
                    return 0;
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew) return 0;

                using (var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName))
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var win = new IslandWindow(uiDir);

                    var stopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    stopTimer.Tick += (s, e) =>
                    {
                        if (stopEvent.WaitOne(0))
                        {
                            stopTimer.Stop();
                            win.Close();
                        }
                    };
                    stopTimer.Start();

                    app.Run(win);
                }
            }
            return 0;
        }
    }
}
