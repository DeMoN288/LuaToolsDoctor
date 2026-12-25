// LuaTools Doctor 1.0
// Diagnoses and fixes "unknown error" on Steam LuaTools/OpenSteamTool games.
// Author: DeMoN288 - https://github.com/DeMoN288/LuaToolsDoctor
// License: MIT (see LICENSE). Modifications allowed, attribution required.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

static class Program
{
    const string AppTitle = "LuaTools Doctor 1.2";

    static bool proxyOn;
    static string proxyUrl = "";
    static string autoConfigUrl = "";
    static string steamDir = "";
    static string plugDir = "";
    static string depotDir = "";
    static string logPath = "";
    static string prevLogPath = "";
    static string settingsPath = "";
    static string hubcapKey = "";
    static string luatoolsVer = "";
    static string hubcapStatus = "не проверен";
    static string curlExe = "";
    static bool hubcapKeyOk;
    static bool dryRun;
    static bool deepLog;
    static HashSet<string> onlyApps = new HashSet<string>();
    static List<string> brokenApps = new List<string>();
    static Dictionary<string, string> appNames = new Dictionary<string, string>();
    static int luaTotal;
    static int luaPinned;
    static int luaUnpinned;
    static int luaSyntaxWarnings;
    static double? maxClockSkewMin;
    static string clockSkewHost = "";
    static List<string> vpnProcs = new List<string>();
    static List<string> tunAdapters = new List<string>();
    static List<int> openPorts = new List<int>();
    static List<string> zapretFound = new List<string>();
    static List<string> servicesFound = new List<string>();

    static Dictionary<string, HRes> directRes = new Dictionary<string, HRes>();
    static Dictionary<string, HRes> proxyRes = new Dictionary<string, HRes>();
    static Dictionary<string, ProbeRes> directProbe = new Dictionary<string, ProbeRes>();

    static StringBuilder report = new StringBuilder();

    class ProbeRes
    {
        public string Ip = "";
        public bool DnsOk;
        public long DnsMs;
        public bool TcpOk;
        public long TcpMs;
        public bool TlsOk;
        public long TlsMs;
        public string Diagnosis = "";
    }

    class HRes
    {
        public bool Ok;
        public int Code;
        public string Body = "";
        public string Err = "";
        public long Ms;
        public bool ViaProxy;
    }

    static void W(string s) { Console.WriteLine(s); report.AppendLine(s); }
    static void Col(ConsoleColor c, string s)
    {
        ConsoleColor old = Console.ForegroundColor;
        Console.ForegroundColor = c;
        Console.WriteLine(s);
        Console.ForegroundColor = old;
        report.AppendLine(s);
    }
    static void Ok(string s) { Col(ConsoleColor.Green, s); }
    static void Warn(string s) { Col(ConsoleColor.Yellow, s); }
    static void Err(string s) { Col(ConsoleColor.Red, s); }
    static void Sec(string s) { W(""); Col(ConsoleColor.Cyan, "=== " + s + " ==="); }

    static void Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try { Console.Title = AppTitle; } catch { }
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        bool autoFix = args != null && args.Any(a => a.Equals("/fix", StringComparison.OrdinalIgnoreCase));
        bool noFix = args != null && args.Any(a => a.Equals("/nofix", StringComparison.OrdinalIgnoreCase));
        dryRun = args != null && args.Any(a => a.Equals("/dry-run", StringComparison.OrdinalIgnoreCase));
        deepLog = args != null && args.Any(a => a.Equals("/deep", StringComparison.OrdinalIgnoreCase));
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("/only", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    foreach (string part in args[i + 1].Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string id = part.Trim();
                        if (Regex.IsMatch(id, @"^\d+$")) onlyApps.Add(id);
                    }
                    i++;
                }
            }
        }

        W(AppTitle + "   " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        if (dryRun) Warn("Режим /dry-run: файлы не изменяются, Steam не перезапускается.");
        if (deepLog) W("Режим /deep: проверяются content_log.txt и content_log.previous.txt.");
        if (onlyApps.Count > 0) W("Фильтр /only: " + string.Join(", ", onlyApps.ToArray()));
        W("");

        ReadProxySettings();
        try
        {
            string c = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (File.Exists(c)) curlExe = c;
        }
        catch { }
        FindSteam();
        ReadLuaToolsInfo();
        if (args != null && args.Any(a => a.Equals("/nokey", StringComparison.OrdinalIgnoreCase))) hubcapKey = "";

        if (args != null && args.Length >= 1 && args[0].Equals("/rollback", StringComparison.OrdinalIgnoreCase))
        {
            string targetId = args.Length >= 2 && Regex.IsMatch(args[1], @"^\d+$") ? args[1] : null;
            RollbackBackups(targetId);
            SaveReport();
            Console.Write("Готово. Enter...");
            try { Console.ReadLine(); } catch { }
            return;
        }

        if (args != null && args.Length >= 2 && args[0].Equals("/pin", StringComparison.OrdinalIgnoreCase))
        {
            string bd = GetBackupDir();
            PinInstalledBuild(args[1], bd);
            SaveReport();
            Console.Write("Готово. Enter...");
            try { Console.ReadLine(); } catch { }
            return;
        }

        Sec("1. Сеть и обход блокировок");
        CheckAdaptersAndVpn();
        CheckZapret();
        CheckServices();

        Sec("2. LuaTools");
        CheckLuaToolsProcess();
        CheckHubcapKey();

        Sec("3. Steam и lua-файлы");
        CheckLuas();

        Sec("4. Доступность хостов (напрямую и через прокси)");
        TestHosts();

        Sec("5. Вердикт");
        MakeVerdict();

        if (!noFix && brokenApps.Count > 0)
        {
            W("");
            string mode = hubcapKeyOk
                ? "скачать свежие lua + manifest с Hubcap"
                : "закрепить текущий установленный билд (Hubcap-ключ не нужен)";
            bool go = autoFix || dryRun;
            if (!go)
            {
                Console.Write("Починить найденные игры сейчас (" + mode + ")? [Y/n]: ");
                string ans = Console.ReadLine();
                go = ans == null || !ans.Trim().StartsWith("n", StringComparison.OrdinalIgnoreCase);
            }
            if (go) FixApps();
        }

        SaveReport();
        W("");
        Console.WriteLine("Нажми Enter для выхода...");
        try { Console.ReadLine(); } catch { }
    }

    // ---------------- settings / files ----------------

    static void ReadProxySettings()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (k != null)
                {
                    object en = k.GetValue("ProxyEnable");
                    object srv = k.GetValue("ProxyServer");
                    object aut = k.GetValue("AutoConfigURL");
                    if (en != null && Convert.ToInt32(en) == 1 && srv != null)
                    {
                        string s = srv.ToString();
                        if (s.Contains("="))
                        {
                            string pick = "";
                            foreach (string part in s.Split(';'))
                            {
                                string p = part.Trim();
                                if (p.StartsWith("http=", StringComparison.OrdinalIgnoreCase)) { pick = p.Substring(5); break; }
                                if (pick == "" && p.Contains("=")) pick = p.Substring(p.IndexOf('=') + 1);
                            }
                            s = pick;
                        }
                        if (!s.StartsWith("http://") && !s.StartsWith("https://")) s = "http://" + s;
                        proxyOn = true;
                        proxyUrl = s;
                    }
                    if (aut != null) autoConfigUrl = aut.ToString();
                }
            }
        }
        catch { }
    }

    static void FindSteam()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                if (k != null)
                {
                    object p = k.GetValue("SteamPath");
                    if (p != null) steamDir = p.ToString().Replace('/', '\\');
                }
            }
        }
        catch { }
        if (string.IsNullOrEmpty(steamDir) || !Directory.Exists(steamDir))
        {
            string fb = @"C:\Program Files (x86)\Steam";
            if (Directory.Exists(fb)) steamDir = fb;
        }
        plugDir = Path.Combine(steamDir, @"config\stplug-in");
        depotDir = Path.Combine(steamDir, "depotcache");
        logPath = Path.Combine(steamDir, @"logs\content_log.txt");
        prevLogPath = Path.Combine(steamDir, @"logs\content_log.previous.txt");
    }

    static string GetBackupDir()
    {
        string exeDir = "";
        try { exeDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }
        if (string.IsNullOrEmpty(exeDir)) exeDir = Environment.CurrentDirectory;
        return Path.Combine(exeDir, "backups");
    }

    static string GetAppDisplay(string appId)
    {
        string nm = "";
        if (appNames.ContainsKey(appId) && !string.IsNullOrEmpty(appNames[appId]))
            nm = appNames[appId];
        else
            nm = ResolveAppName(appId);
        return string.IsNullOrEmpty(nm) ? appId : appId + " (" + nm + ")";
    }

    static string ResolveAppName(string appId)
    {
        try
        {
            string lua = Path.Combine(plugDir, appId + ".lua");
            if (File.Exists(lua))
            {
                foreach (string h in File.ReadAllLines(lua).Take(6))
                {
                    Match mm = Regex.Match(h, @"^--\s+\d+\s+-\s+(.+)$");
                    if (mm.Success)
                    {
                        string nm = mm.Groups[1].Value.Trim();
                        appNames[appId] = nm;
                        return nm;
                    }
                }
            }
        }
        catch { }
        try
        {
            string acf = FindAppManifest(appId);
            if (acf != null && File.Exists(acf))
            {
                Match mn = Regex.Match(File.ReadAllText(acf), "\"name\"\\s*\"([^\"]+)\"");
                if (mn.Success)
                {
                    string nm = mn.Groups[1].Value.Trim();
                    appNames[appId] = nm;
                    return nm;
                }
            }
        }
        catch { }
        return "";
    }

    static void ReadLuaToolsInfo()
    {
        settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"LuaToolsGui\settings.json");
        if (File.Exists(settingsPath))
        {
            try
            {
                string t = File.ReadAllText(settingsPath);
                Match m = Regex.Match(t, "\"HubcapApiKey\"\\s*:\\s*\"([^\"]*)\"");
                if (m.Success) hubcapKey = m.Groups[1].Value;
            }
            catch { }
        }
        string verFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"LuaTools\current\sq.version");
        if (File.Exists(verFile))
        {
            try
            {
                string t = File.ReadAllText(verFile);
                Match m = Regex.Match(t, "<version>([^<]+)</version>");
                if (m.Success) luatoolsVer = m.Groups[1].Value;
            }
            catch { }
        }
    }

    // ---------------- checks ----------------

    static bool ProcessRunning(string namePart)
    {
        try
        {
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.ProcessName.IndexOf(namePart, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
        return false;
    }

    static void CheckAdaptersAndVpn()
    {
        W("Настройки прокси Windows:");
        if (proxyOn) Ok("  системный прокси: ВКЛЮЧЁН -> " + proxyUrl);
        else Warn("  системный прокси: выключен");
        if (autoConfigUrl != "") W("  AutoConfigURL: " + autoConfigUrl);

        W("Сетевые адаптеры (активные):");
        int upCount = 0;
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                upCount++;
                string desc = ni.Description ?? "";
                string d = desc.ToLowerInvariant();
                string nm = (ni.Name ?? "").ToLowerInvariant();
                if (d.Contains("teredo") || nm.Contains("teredo") || d.Contains("isatap") || d.Contains("6to4") || nm.Contains("pseudo-interface"))
                {
                    W("  - " + ni.Name + ": " + desc + "  [туннель Windows, не VPN]");
                    continue;
                }
                bool isTun = d.Contains("wireguard") || d.Contains("wintun") || d.Contains("tap-windows") || d.Contains("sing-box") ||
                             d.Contains("openvpn") || d.Contains("amnezia") || d.Contains("tailscale") || d.Contains("zerotier") ||
                             d.Contains("clash") || d.Contains("mihomo") || d.Contains("tun") || d.Contains("throne") || d.Contains("nebula");
                if (isTun) tunAdapters.Add(ni.Name + " (" + desc + ")");
                W("  - " + ni.Name + ": " + desc + (isTun ? "  [VPN/TUN]" : ""));
            }
        }
        catch { }
        if (upCount == 0) Err("  активных адаптеров нет - интернета нет?");

        W("Программы обхода (процессы):");
        string[] vpnWords = { "throne", "sing-box", "singbox", "xray", "v2ray", "clash", "mihomo", "nekobox", "nekoray", "nekort", "outline", "openvpn", "wireguard", "amnezia", "shadowsocks", "tun2socks", "tgwsproxy", "warp", "tailscale", "zerotier", "v2raya", "trojan", "hiddify", "streisand", "karing", "flclash", "proxifier" };
        try
        {
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName;
                    string l = n.ToLowerInvariant();
                    bool hit = false;
                    foreach (string w in vpnWords)
                    {
                        if (l.Contains(w)) { hit = true; break; }
                    }
                    if (!hit && (l == "tor" || l.StartsWith("tor-"))) hit = true;
                    if (hit && !vpnProcs.Contains(n)) vpnProcs.Add(n);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
        if (vpnProcs.Count > 0) Ok("  запущены: " + string.Join(", ", vpnProcs.ToArray()));
        else Warn("  VPN/прокси-клиенты не запущены");

        W("Локальные прокси-порты (проверка 127.0.0.1):");
        int[] ports = { 2080, 2081, 1080, 1081, 10808, 10809, 7890, 7891, 7897, 9050, 9150, 8889 };
        foreach (int port in ports)
        {
            if (PortOpen("127.0.0.1", port, 250)) openPorts.Add(port);
        }
        if (openPorts.Count > 0) Ok("  слушаются: " + string.Join(", ", openPorts.Select(x => x.ToString()).ToArray()));
        else Warn("  ни один известный прокси-порт не отвечает");

        if (proxyOn && !IsProxyAlive())
            Err("  системный прокси прописан (" + proxyUrl + "), но порт не отвечает!");
    }

    static bool PortOpen(string host, int port, int timeoutMs)
    {
        try
        {
            using (TcpClient c = new TcpClient())
            {
                IAsyncResult ar = c.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) return false;
                c.EndConnect(ar);
                return true;
            }
        }
        catch { return false; }
    }

    static bool IsProxyAlive()
    {
        if (!proxyOn) return false;
        try
        {
            Uri u = new Uri(proxyUrl);
            return PortOpen(u.Host, u.Port, 400);
        }
        catch { return false; }
    }

    static void CheckZapret()
    {
        W("Zapret / GoodbyeDPI:");
        try
        {
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string l = p.ProcessName.ToLowerInvariant();
                    if (l.Contains("winws") || l.Contains("zapret") || l.Contains("goodbyedpi") || l.Contains("goodbye"))
                        if (!zapretFound.Contains("процесс: " + p.ProcessName)) zapretFound.Add("процесс: " + p.ProcessName);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }

        try
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                List<string> probes = new List<string>();
                probes.Add(d.RootDirectory.FullName);
                try
                {
                    foreach (string sub in Directory.GetDirectories(d.RootDirectory.FullName))
                    {
                        string sn = Path.GetFileName(sub).ToLowerInvariant();
                        if (sn == "obxod" || sn == "tools" || sn == "zapret" || sn.Contains("zapret")) probes.Add(sub);
                    }
                }
                catch { }
                foreach (string probe in probes)
                {
                    try
                    {
                        foreach (string dir in Directory.GetDirectories(probe))
                        {
                            string dn = Path.GetFileName(dir).ToLowerInvariant();
                            if (dn.Contains("zapret") || dn.Contains("goodbyedpi") || dn.Contains("дпи"))
                            {
                                string winws = Path.Combine(Path.Combine(dir, "bin"), "winws.exe");
                                string note = File.Exists(winws) ? " (bin\\winws.exe есть)" : "";
                                string line = "папка: " + dir + note;
                                if (!zapretFound.Contains(line)) zapretFound.Add(line);
                            }
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        if (zapretFound.Count > 0)
        {
            Ok("  найден:");
            foreach (string z in zapretFound) W("    - " + z);
        }
        else
        {
            Warn("  не найден (ни процессов winws/zapret, ни папок zapret*/goodbyedpi*)");
        }
    }

    static void CheckServices()
    {
        W("Службы VPN/обхода (реестр):");
        string[] words = { "zapret", "winws", "goodbye", "wireguard", "openvpn", "amnezia", "warp", "tailscale", "throne", "sing-box", "xray", "clash", "shadowsocks", "v2ray" };
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (k != null)
                {
                    foreach (string name in k.GetSubKeyNames())
                    {
                        string l = name.ToLowerInvariant();
                        foreach (string w in words)
                        {
                            if (l.Contains(w)) { servicesFound.Add(name); break; }
                        }
                    }
                }
            }
        }
        catch { }
        if (servicesFound.Count > 0) W("  " + string.Join(", ", servicesFound.ToArray()));
        else W("  нет");
    }

    static void CheckLuaToolsProcess()
    {
        W("Установка: " + (luatoolsVer != "" ? "LuaTools v" + luatoolsVer : "НЕ НАЙДЕНА (%LOCALAPPDATA%\\LuaTools)"));
        W("Настройки: " + (File.Exists(settingsPath) ? settingsPath : "НЕ НАЙДЕНЫ (" + settingsPath + ")"));
        W("HubcapApiKey: " + (hubcapKey == "" ? "НЕ ЗАДАН" : "задан (…" + (hubcapKey.Length > 4 ? hubcapKey.Substring(hubcapKey.Length - 4) : "") + ")"));
        if (ProcessRunning("LuaTools")) Ok("LuaTools запущен");
        else W("LuaTools не запущен");
    }

    static HRes Request(string url, bool viaProxy, string auth, int timeoutMs)
    {
        HRes r = new HRes();
        r.ViaProxy = viaProxy;
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.UserAgent = "LuaToolsDoctor/1.0";
            if (viaProxy) req.Proxy = new WebProxy(proxyUrl);
            else req.Proxy = null;
            if (!string.IsNullOrEmpty(auth)) req.Headers["Authorization"] = auth;
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    r.Code = (int)resp.StatusCode;
                    r.Ok = true;
                    CheckServerClock(resp.Headers["Date"], url);
                    using (Stream s = resp.GetResponseStream())
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                        r.Body = sr.ReadToEnd();
                }
            }
            catch (WebException we)
            {
                if (we.Response != null)
                {
                    HttpWebResponse wr = (HttpWebResponse)we.Response;
                    r.Code = (int)wr.StatusCode;
                    r.Ok = true;
                    CheckServerClock(wr.Headers["Date"], url);
                    try
                    {
                        using (Stream s = wr.GetResponseStream())
                        using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                            r.Body = sr.ReadToEnd();
                    }
                    catch { }
                }
                else
                {
                    r.Ok = false;
                    r.Err = we.Status.ToString();
                }
            }
        }
        catch (Exception ex)
        {
            r.Ok = false;
            r.Err = ex.GetType().Name;
        }
        sw.Stop();
        r.Ms = sw.ElapsedMilliseconds;
        return r;
    }

    static void CheckHubcapKey()
    {
        if (hubcapKey == "")
        {
            Warn("Hubcap-ключ не задан -> Sadie (Hubcap) будет UNAVAILABLE, авто-починка не сработает.");
            hubcapStatus = "нет ключа";
            return;
        }
        string url = "https://hubcapmanifest.com/api/v1/user/stats?api_key=" + Uri.EscapeDataString(hubcapKey);
        HRes r = null;
        if (proxyOn && IsProxyAlive()) r = GetText(url, null, true, 8);
        if (r == null || !r.Ok)
        {
            HRes r2 = GetText(url, null, false, 8);
            if (r == null || r2.Ok) r = r2;
        }
        if (r == null || !r.Ok)
        {
            Warn("Не удалось проверить ключ Hubcap (нет доступа к hubcapmanifest.com).");
            hubcapStatus = "не проверен (нет сети)";
            return;
        }
        if (r.Code == 401 || r.Code == 403)
        {
            Err("Hubcap-ключ отклонён (HTTP " + r.Code + ") - просрочен или неверный.");
            hubcapStatus = "невалидный";
            return;
        }
        if (r.Code != 200)
        {
            Warn("Hubcap ответил HTTP " + r.Code + ".");
            hubcapStatus = "HTTP " + r.Code;
            return;
        }
        string b = r.Body;
        Match mu = Regex.Match(b, "\"username\"\\s*:\\s*\"([^\"]*)\"");
        Match me = Regex.Match(b, "\"api_key_expires_at\"\\s*:\\s*\"([^\"]*)\"");
        Match md = Regex.Match(b, "\"daily_usage\"\\s*:\\s*(\\d+)");
        Match ml = Regex.Match(b, "\"daily_limit\"\\s*:\\s*(\\d+)");
        Match mc = Regex.Match(b, "\"can_make_requests\"\\s*:\\s*(true|false)");
        hubcapKeyOk = mc.Success && mc.Groups[1].Value == "true";
        string info = "ключ OK";
        if (mu.Success) info += ", пользователь " + mu.Groups[1].Value;
        if (me.Success) info += ", истекает " + me.Groups[1].Value;
        if (md.Success && ml.Success) info += ", лимит " + md.Groups[1].Value + "/" + ml.Groups[1].Value;
        if (hubcapKeyOk) Ok("Hubcap: " + info);
        else Warn("Hubcap: " + info + " (can_make_requests=false - лимит/ключ)");
        hubcapStatus = info;
    }

    static void CheckServerClock(string dateHeader, string url)
    {
        if (string.IsNullOrEmpty(dateHeader)) return;
        try
        {
            DateTimeOffset srvTime;
            if (!DateTimeOffset.TryParse(dateHeader, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out srvTime))
                return;
            double skewMin = Math.Abs((DateTimeOffset.UtcNow - srvTime.ToUniversalTime()).TotalMinutes);
            lock (directRes)
            {
                if (!maxClockSkewMin.HasValue || skewMin > maxClockSkewMin.Value)
                {
                    maxClockSkewMin = skewMin;
                    try { clockSkewHost = new Uri(url).Host; } catch { clockSkewHost = url; }
                }
            }
        }
        catch { }
    }

    static bool CheckDirWritable(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            string probe = Path.Combine(dir, ".ltdoctor_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    static bool CheckLuaSyntaxSimple(string text, out string reason)
    {
        reason = "";
        int parens = 0;
        string[] lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            bool inStr = false;
            char q = '\0';
            for (int j = 0; j < line.Length; j++)
            {
                char ch = line[j];
                if (inStr)
                {
                    if (ch == '\\' && j + 1 < line.Length) { j++; continue; }
                    if (ch == q) inStr = false;
                    continue;
                }
                if (ch == '-' && j + 1 < line.Length && line[j + 1] == '-') break;
                if (ch == '"' || ch == '\'') { inStr = true; q = ch; continue; }
                if (ch == '(') parens++;
                else if (ch == ')') parens--;
            }
            if (inStr)
            {
                reason = "незакрытая кавычка в строке " + (i + 1);
                return false;
            }
            if (parens < 0)
            {
                reason = "лишняя ')' в строке " + (i + 1);
                return false;
            }
        }
        if (parens != 0)
        {
            reason = "несбалансированные скобки (diff=" + parens + ")";
            return false;
        }
        return true;
    }

    static void CheckLuas()
    {
        W("Steam: " + (Directory.Exists(steamDir) ? steamDir : "НЕ НАЙДЕН"));
        if (!Directory.Exists(plugDir))
        {
            Err("Нет папки " + plugDir + " - OpenSteamTool/LuaTools не установлен?");
            return;
        }
        if (!Directory.Exists(depotDir))
        {
            try { Directory.CreateDirectory(depotDir); } catch { }
        }
        if (!CheckDirWritable(plugDir)) Err("  нет прав на запись в " + plugDir);
        if (!CheckDirWritable(depotDir)) Err("  нет прав на запись в " + depotDir);
        try
        {
            DriveInfo di = new DriveInfo(Path.GetPathRoot(steamDir));
            if (di.IsReady)
            {
                double freeGb = di.AvailableFreeSpace / 1073741824.0;
                if (freeGb < 2.0) Warn("  мало свободного места на " + di.Name + " — " + freeGb.ToString("0.0") + " ГБ");
                else W("  свободно на диске " + di.Name + " " + freeGb.ToString("0.0") + " ГБ");
            }
        }
        catch { }

        string[] luas = Directory.GetFiles(plugDir, "*.lua");
        luaTotal = luas.Length;
        foreach (string f in luas)
        {
            try
            {
                string t = File.ReadAllText(f);
                bool pinned = Regex.IsMatch(t, @"(?m)^\s*setManifestid\s*\(");
                if (pinned) luaPinned++; else luaUnpinned++;
                string badReason;
                if (!CheckLuaSyntaxSimple(t, out badReason))
                {
                    luaSyntaxWarnings++;
                    if (luaSyntaxWarnings <= 5) Warn("  возможная ошибка синтаксиса в " + Path.GetFileName(f) + ": " + badReason);
                }
            }
            catch { }
        }
        W("lua-файлов в stplug-in: " + luaTotal + "  (манифест закреплён: " + luaPinned + ", НЕ закреплён: " + luaUnpinned + ")");
        if (luaSyntaxWarnings > 5) Warn("  ...и ещё " + (luaSyntaxWarnings - 5) + " файлов с подозрительным синтаксисом.");
        if (luaUnpinned > 0)
            Warn("  " + luaUnpinned + " lua без setManifestid - именно они ловят 'НЕИЗВЕСТНАЯ ОШИБКА' при выходе нового билда.");

        List<string> logsToScan = new List<string>();
        if (deepLog && File.Exists(prevLogPath)) logsToScan.Add(prevLogPath);
        if (File.Exists(logPath)) logsToScan.Add(logPath);
        if (logsToScan.Count == 0)
        {
            Warn("content_log.txt не найден: " + logPath);
            return;
        }

        HashSet<string> seen = new HashSet<string>();
        foreach (string lp in logsToScan)
        {
            string[] all;
            try { all = ReadAllLinesShared(lp); }
            catch { Warn("Не удалось прочитать " + Path.GetFileName(lp) + " (Steam занят?)"); continue; }

            int start = 0;
            if (!deepLog || lp == logPath)
            {
                for (int i = all.Length - 1; i >= 0; i--)
                {
                    if (all[i].Contains("] Client version:")) { start = i; break; }
                }
            }
            for (int i = start; i < all.Length; i++)
            {
                Match m = Regex.Match(all[i], @"BYldRequestDepotManifest\(App:\s*(\d+),.*Failed to get manifest request code");
                if (m.Success)
                {
                    string id = m.Groups[1].Value;
                    if (onlyApps.Count > 0 && !onlyApps.Contains(id)) continue;
                    if (seen.Contains(id)) continue;
                    seen.Add(id);
                    string lua = Path.Combine(plugDir, id + ".lua");
                    if (File.Exists(lua))
                    {
                        brokenApps.Add(id);
                        ResolveAppName(id);
                    }
                }
            }
        }
        if (brokenApps.Count > 0)
        {
            Err("Игры с ошибкой загрузки манифеста (" + (deepLog ? "включая предыдущую сессию" : "текущая сессия Steam") + ", " + brokenApps.Count + "):");
            foreach (string id in brokenApps) W("    " + GetAppDisplay(id));
        }
        else
        {
            Ok("Активных ошибок 'Failed to get manifest request code' " + (deepLog ? "в логах Steam" : "в текущей сессии Steam") + " нет.");
        }
    }

    static void TestHosts()
    {
        string[,] hosts = {
            { "lua.tools", "https://lua.tools/" },
            { "api.steamcmd.net", "https://api.steamcmd.net/v1/info/730" },
            { "hubcapmanifest.com", "https://hubcapmanifest.com/" },
            { "api.github.com", "https://api.github.com/" },
            { "raw.githubusercontent.com", "https://raw.githubusercontent.com/" },
            { "store.steampowered.com", "https://store.steampowered.com/" },
            { "applist.morrenus.xyz", "https://applist.morrenus.xyz/" },
            { "db.lua.tools", "https://db.lua.tools/" }
        };
        int n = hosts.GetLength(0);
        bool useProxy = proxyOn && IsProxyAlive();
        List<Task> tasks = new List<Task>();
        for (int i = 0; i < n; i++)
        {
            string name = hosts[i, 0];
            string url = hosts[i, 1];
            tasks.Add(Task.Factory.StartNew(() => { HRes rr = Request(url, false, null, 5000); lock (directRes) { directRes[name] = rr; } }));
            if (useProxy)
                tasks.Add(Task.Factory.StartNew(() => { HRes rr = curlExe != "" ? CurlGet(url, null, proxyUrl, 6, false) : Request(url, true, null, 6000); lock (proxyRes) { proxyRes[name] = rr; } }));
        }
        Task.WaitAll(tasks.ToArray());

        W(string.Format("{0,-24} {1,-28} {2}", "хост", "напрямую", useProxy ? "через прокси " + proxyUrl : ""));
        for (int i = 0; i < n; i++)
        {
            string name = hosts[i, 0];
            string d = FmtRes(directRes[name]);
            string p = useProxy && proxyRes.ContainsKey(name) ? FmtRes(proxyRes[name]) : "-";
            W(string.Format("{0,-24} {1,-28} {2}", name, d, p));
        }
        if (!useProxy && proxyOn) W("(системный прокси прописан, но не отвечает - колонка 'через прокси' пропущена)");

        // Разбор причины для хостов, которые не открылись напрямую: DNS -> TCP:443 -> TLS 1.2
        List<int> failedDirect = new List<int>();
        for (int i = 0; i < n; i++)
        {
            string name = hosts[i, 0];
            if (!directRes[name].Ok) failedDirect.Add(i);
        }
        if (failedDirect.Count > 0)
        {
            List<Task> pTasks = new List<Task>();
            foreach (int idx in failedDirect)
            {
                string name = hosts[idx, 0];
                string host = new Uri(hosts[idx, 1]).Host;
                pTasks.Add(Task.Factory.StartNew(() =>
                {
                    ProbeRes pr = ProbeHostDirect(host);
                    lock (directProbe) { directProbe[name] = pr; }
                }));
            }
            Task.WaitAll(pTasks.ToArray());

            W("");
            W("Разбор сбоев напрямую (DNS -> TCP:443 -> TLS 1.2):");
            foreach (int idx in failedDirect)
            {
                string name = hosts[idx, 0];
                if (!directProbe.ContainsKey(name)) continue;
                ProbeRes pr = directProbe[name];
                string dnsPart = pr.DnsOk ? "OK(" + pr.DnsMs + "мс, " + pr.Ip + ")" : "FAIL";
                string tcpPart = !pr.DnsOk ? "-" : (pr.TcpOk ? "OK(" + pr.TcpMs + "мс)" : "FAIL(" + pr.TcpMs + "мс)");
                string tlsPart = !pr.TcpOk ? "-" : (pr.TlsOk ? "OK(" + pr.TlsMs + "мс)" : "FAIL(" + pr.TlsMs + "мс)");
                W(string.Format("  {0,-24} DNS:{1}  TCP:{2}  TLS:{3}  => {4}", name, dnsPart, tcpPart, tlsPart, pr.Diagnosis));
            }
        }
    }

    static ProbeRes ProbeHostDirect(string host)
    {
        ProbeRes pr = new ProbeRes();
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            IPAddress[] addrs = Dns.GetHostAddresses(host);
            sw.Stop();
            pr.DnsMs = sw.ElapsedMilliseconds;
            IPAddress pick = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
            if (pick != null)
            {
                pr.DnsOk = true;
                pr.Ip = pick.ToString();
            }
        }
        catch
        {
            sw.Stop();
            pr.DnsMs = sw.ElapsedMilliseconds;
        }
        if (!pr.DnsOk)
        {
            pr.Diagnosis = "DNS-ошибка (не резолвится)";
            return pr;
        }

        sw = Stopwatch.StartNew();
        using (TcpClient c = new TcpClient())
        {
            try
            {
                IAsyncResult ar = c.BeginConnect(host, 443, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(3000, false))
                {
                    sw.Stop();
                    pr.TcpMs = sw.ElapsedMilliseconds;
                    pr.Diagnosis = "TCP:443 таймаут (блок по IP?)";
                    return pr;
                }
                c.EndConnect(ar);
                sw.Stop();
                pr.TcpMs = sw.ElapsedMilliseconds;
                pr.TcpOk = true;
            }
            catch
            {
                sw.Stop();
                pr.TcpMs = sw.ElapsedMilliseconds;
                pr.Diagnosis = "TCP:443 сброс/отказ (блок по IP?)";
                return pr;
            }

            sw = Stopwatch.StartNew();
            try
            {
                using (SslStream ssl = new SslStream(c.GetStream(), false))
                {
                    ssl.ReadTimeout = 3500;
                    ssl.WriteTimeout = 3500;
                    ssl.AuthenticateAsClient(host, null, (SslProtocols)3072, false);
                    sw.Stop();
                    pr.TlsMs = sw.ElapsedMilliseconds;
                    pr.TlsOk = true;
                }
            }
            catch
            {
                sw.Stop();
                pr.TlsMs = sw.ElapsedMilliseconds;
                pr.Diagnosis = "TLS/SNI сбой (DPI-фильтр?)";
                return pr;
            }
        }

        pr.Diagnosis = "HTTP/L7 таймаут (DNS+TCP+TLS живы)";
        return pr;
    }

    static string FmtRes(HRes r)
    {
        if (r == null) return "-";
        if (r.Ok) return "OK HTTP " + r.Code + " (" + r.Ms + " мс)";
        return "FAIL " + r.Err + " (" + r.Ms + " мс)";
    }

    static bool OkD(string name) { return directRes.ContainsKey(name) && directRes[name].Ok; }
    static bool OkP(string name) { return proxyRes.ContainsKey(name) && proxyRes[name].Ok; }

    static void MakeVerdict()
    {
        bool proxyAlive = proxyOn && IsProxyAlive();
        string[] critical = { "lua.tools", "api.steamcmd.net", "hubcapmanifest.com", "applist.morrenus.xyz" };
        int proxiedOk = 0; int directOk = 0;
        foreach (string h in critical)
        {
            if (OkD(h)) directOk++;
            if (OkP(h)) proxiedOk++;
        }

        if (proxyOn)
        {
            if (!proxyAlive)
            {
                Err("ПРОБЛЕМА: в Windows прописан прокси " + proxyUrl + ", но он НЕ ОТВЕЧАЕТ. Запусти Throne/VPN-клиент или отключи прокси в системе.");
            }
            else if (proxiedOk == critical.Length)
            {
                Ok("Сеть: системный прокси " + proxyUrl + " работает, все ключевые API доступны через него.");
                if (directOk < critical.Length)
                    Warn("  Если LuaTools всё равно пишет 'нет сети': проверь, что в VPN-клиенте трафик LuaTools.exe реально идёт через прокси, а не напрямую (в Throne - правило 'Simple Process Name Proxy' / список доменов).");
            }
            else
            {
                Warn("Сеть: прокси " + proxyUrl + " работает, но не всё доступно через него:");
                foreach (string h in critical) if (!OkP(h)) W("    недоступен: " + h + " (" + FmtRes(proxyRes.ContainsKey(h) ? proxyRes[h] : null) + ")");
            }
        }
        else
        {
            if (directOk == critical.Length)
            {
                Ok("Сеть: прямой доступ ко всем ключевым API есть (VPN/прокси не нужен).");
            }
            else
            {
                Err("Сеть: без обхода часть API недоступна (напрямую работает " + directOk + " из " + critical.Length + "):");
                foreach (string h in critical) if (!OkD(h)) W("    недоступен напрямую: " + h);
                if (zapretFound.Count > 0)
                {
                    bool zapretRunning = zapretFound.Any(z => z.StartsWith("процесс:"));
                    if (zapretRunning) Warn("    zapret/GoodbyeDPI запущен, но этих хостов он не спасает - нужен VPN/прокси (Throne и т.п.).");
                    else Warn("    zapret/GoodbyeDPI найден, но НЕ запущен - либо запусти его, либо подними VPN/прокси (Throne).");
                }
                else
                {
                    Warn("    обходов не найдено: нужен VPN/прокси (например Throne) или zapret/GoodbyeDPI.");
                }
            }
        }

        if (tunAdapters.Count > 0) Ok("VPN-интерфейс активен: " + string.Join("; ", tunAdapters.ToArray()));
        else if (vpnProcs.Count > 0) W("VPN/прокси-процессы есть (" + string.Join(", ", vpnProcs.ToArray()) + "), но TUN-интерфейса нет (работает только как системный прокси).");
        else W("VPN/прокси-клиент не обнаружен.");

        if (maxClockSkewMin.HasValue && maxClockSkewMin.Value > 5.0)
        {
            Warn("Системные часы расходятся с " + clockSkewHost + " на " + maxClockSkewMin.Value.ToString("0") + " мин — проверь дату/время Windows (может ломать TLS/HTTPS).");
        }

        W("");
        W("LuaTools: " + (luatoolsVer != "" ? "v" + luatoolsVer : "не установлен") +
          " | Hubcap: " + hubcapStatus +
          " | lua: " + luaPinned + "/" + luaTotal + " закреплены" +
          (luaSyntaxWarnings > 0 ? " (синтаксис? " + luaSyntaxWarnings + ")" : "") +
          " | ошибок в Steam: " + brokenApps.Count);

        if (brokenApps.Count > 0)
        {
            if (hubcapKeyOk) Warn("ВЕРДИКТ: причина ошибок - устаревшие lua (нет актуального manifest). Чинится автоматически: свежие lua+manifest с Hubcap.");
            else Warn("ВЕРДИКТ: причина ошибок - устаревшие lua. Hubcap-ключа нет, но ошибку можно убрать закреплением текущего установленного билда (без ключа и без скачивания).");
        }
        else if (proxyOn && !proxyAlive)
        {
            Err("ВЕРДИКТ: проблема в сети/прокси - прокси не запущен, LuaTools получит 'нет сети'.");
        }
        else if (luaUnpinned > 0)
        {
            Warn("ВЕРДИКТ: сейчас ошибок нет, но " + luaUnpinned + " lua без закреплённого манифеста - при выходе нового билда ошибка может вернуться.");
        }
        else
        {
            Ok("ВЕРДИКТ: явных проблем не найдено.");
        }
    }

    // ---------------- fix ----------------

    static string FindAppManifest(string appId)
    {
        List<string> roots = new List<string>();
        roots.Add(steamDir);
        try
        {
            string lf = Path.Combine(steamDir, @"steamapps\libraryfolders.vdf");
            if (File.Exists(lf))
            {
                string t = File.ReadAllText(lf);
                foreach (Match m in Regex.Matches(t, "\"path\"\\s*\"([^\"]+)\""))
                {
                    string pth = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (!roots.Contains(pth)) roots.Add(pth);
                }
            }
        }
        catch { }
        foreach (string r in roots)
        {
            string p = Path.Combine(r, "steamapps", "appmanifest_" + appId + ".acf");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static Dictionary<string, string[]> ParseInstalledDepots(string acfText)
    {
        Dictionary<string, string[]> res = new Dictionary<string, string[]>();
        Match mi = Regex.Match(acfText, "\"InstalledDepots\"\\s*\\{");
        if (!mi.Success) return res;
        int open = acfText.IndexOf('{', mi.Index + mi.Length - 1);
        if (open < 0) return res;
        int depth = 0; int end = -1;
        for (int k = open; k < acfText.Length; k++)
        {
            if (acfText[k] == '{') depth++;
            else if (acfText[k] == '}')
            {
                depth--;
                if (depth == 0) { end = k; break; }
            }
        }
        if (end < 0) return res;
        string block = acfText.Substring(open + 1, end - open - 1);
        foreach (Match m in Regex.Matches(block, "\"(\\d+)\"\\s*\\{([^{}]*)\\}"))
        {
            string depot = m.Groups[1].Value;
            string inner = m.Groups[2].Value;
            Match mm = Regex.Match(inner, "\"manifest\"\\s*\"(\\d+)\"");
            Match ms = Regex.Match(inner, "\"size\"\\s*\"(\\d+)\"");
            if (mm.Success) res[depot] = new string[] { mm.Groups[1].Value, ms.Success ? ms.Groups[1].Value : "" };
        }
        return res;
    }

    static bool PinInstalledBuild(string appId, string backupDir)
    {
        string acf = FindAppManifest(appId);
        if (acf == null) { Err("  appmanifest_" + appId + ".acf не найден в библиотеках Steam."); return false; }
        string luaPath = Path.Combine(plugDir, appId + ".lua");
        if (!File.Exists(luaPath)) { Err("  " + luaPath + " не найден."); return false; }
        Dictionary<string, string[]> depots = ParseInstalledDepots(File.ReadAllText(acf));
        if (depots.Count == 0) { Err("  в appmanifest нет InstalledDepots."); return false; }
        string lua = File.ReadAllText(luaPath);
        string orig = lua;
        int pinned = 0;
        foreach (KeyValuePair<string, string[]> kv in depots)
        {
            string depot = kv.Key;
            string man = kv.Value[0];
            string size = kv.Value[1];
            string manFile = Path.Combine(depotDir, depot + "_" + man + ".manifest");
            if (!File.Exists(manFile))
            {
                Warn("  нет " + depot + "_" + man + ".manifest в depotcache - закрепить нельзя, пропускаю.");
                continue;
            }
            string lineVal = "setManifestid(" + depot + ", \"" + man + "\"" + (size != "" ? ", " + size : "") + ")";
            string patPinnedSame = "(?m)^\\s*setManifestid\\s*\\(\\s*" + depot + "\\s*,\\s*\"" + man + "\"";
            if (Regex.IsMatch(lua, patPinnedSame)) { Ok("  депо " + depot + " уже закреплён на этот билд."); pinned++; continue; }
            string patCommented = "(?m)^(\\s*)--\\s*setManifestid\\(\\s*" + depot + "\\s*,.*$";
            if (Regex.IsMatch(lua, patCommented))
            {
                lua = Regex.Replace(lua, patCommented, m => m.Groups[1].Value + lineVal);
                pinned++;
                continue;
            }
            string patActive = "(?m)^(\\s*)setManifestid\\s*\\(\\s*" + depot + "\\s*,.*$";
            if (Regex.IsMatch(lua, patActive))
            {
                lua = Regex.Replace(lua, patActive, m => m.Groups[1].Value + lineVal);
                pinned++;
                continue;
            }
            string patAdd = "(?m)^(\\s*addappid\\s*\\(\\s*" + depot + "\\s*,[^\\r\\n]*)$";
            if (Regex.IsMatch(lua, patAdd))
            {
                lua = Regex.Replace(lua, patAdd, m => m.Value + "\r\n" + lineVal);
                pinned++;
                continue;
            }
            lua = lua.TrimEnd() + "\r\n" + lineVal + "\r\n";
            pinned++;
        }
        if (pinned == 0) return false;
        if (lua != orig)
        {
            if (dryRun)
            {
                Warn("[" + GetAppDisplay(appId) + "] [dry-run] обновил бы setManifestid в " + luaPath + " (депо: " + pinned + ")");
                return true;
            }
            try
            {
                if (!Directory.Exists(backupDir)) Directory.CreateDirectory(backupDir);
                File.Copy(luaPath, Path.Combine(backupDir, appId + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".lua"), true);
            }
            catch { }
            File.WriteAllText(luaPath, lua, new UTF8Encoding(false));
            Ok("[" + GetAppDisplay(appId) + "] закреплён установленный билд в " + luaPath);
        }
        else
        {
            Ok("[" + GetAppDisplay(appId) + "] уже закреплён.");
        }
        return true;
    }

    static int ExtractArchiveSafe(string zipPath, string destDir, out int nLua, out int nMan, string backupDir)
    {
        nLua = 0;
        nMan = 0;
        string fullDest = Path.GetFullPath(destDir);
        if (!fullDest.EndsWith(Path.DirectorySeparatorChar.ToString()))
            fullDest += Path.DirectorySeparatorChar;
        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (ext != ".lua" && ext != ".manifest") continue;
                string safeName = Path.GetFileName(entry.Name);
                if (string.IsNullOrEmpty(safeName) || safeName.Contains("..")) continue;
                string extracted = Path.GetFullPath(Path.Combine(fullDest, safeName));
                if (!extracted.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase)) continue;
                if (dryRun)
                {
                    if (ext == ".lua") nLua++;
                    else if (ext == ".manifest") nMan++;
                    continue;
                }
                entry.ExtractToFile(extracted, true);
                if (ext == ".lua")
                {
                    string dst = Path.Combine(plugDir, safeName);
                    if (File.Exists(dst))
                    {
                        try { File.Copy(dst, Path.Combine(backupDir, Path.GetFileNameWithoutExtension(safeName) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".lua"), true); } catch { }
                    }
                    File.Copy(extracted, dst, true);
                    nLua++;
                }
                else if (ext == ".manifest")
                {
                    string dst = Path.Combine(depotDir, safeName);
                    File.Copy(extracted, dst, true);
                    nMan++;
                }
            }
        }
        return nLua + nMan;
    }

    static void RollbackBackups(string targetAppId)
    {
        string backupDir = GetBackupDir();
        if (!Directory.Exists(backupDir))
        {
            Err("Папка бэкапов не найдена: " + backupDir);
            return;
        }
        string[] files = Directory.GetFiles(backupDir, "*.lua");
        if (files.Length == 0)
        {
            Warn("В " + backupDir + " нет сохранённых .lua бэкапов.");
            return;
        }
        Dictionary<string, string> latest = new Dictionary<string, string>();
        foreach (string f in files)
        {
            string name = Path.GetFileNameWithoutExtension(f);
            Match m = Regex.Match(name, @"^(\d+)_(\d{8}_\d{6})$");
            if (!m.Success) continue;
            string id = m.Groups[1].Value;
            if (!string.IsNullOrEmpty(targetAppId) && id != targetAppId) continue;
            if (!latest.ContainsKey(id) || string.CompareOrdinal(Path.GetFileName(f), Path.GetFileName(latest[id])) > 0)
                latest[id] = f;
        }
        if (latest.Count == 0)
        {
            Warn(string.IsNullOrEmpty(targetAppId) ? "Подходящих бэкапов не найдено." : "Бэкапов для AppID " + targetAppId + " не найдено.");
            return;
        }
        int restored = 0;
        foreach (KeyValuePair<string, string> kv in latest)
        {
            string dst = Path.Combine(plugDir, kv.Key + ".lua");
            if (dryRun)
            {
                Warn("[" + GetAppDisplay(kv.Key) + "] [dry-run] восстановил бы из " + Path.GetFileName(kv.Value));
            }
            else
            {
                try
                {
                    File.Copy(kv.Value, dst, true);
                    Ok("[" + GetAppDisplay(kv.Key) + "] восстановлен из " + Path.GetFileName(kv.Value));
                    restored++;
                }
                catch (Exception ex)
                {
                    Err("[" + GetAppDisplay(kv.Key) + "] ошибка восстановления: " + ex.Message);
                }
            }
        }
        if (!dryRun && restored > 0) Ok("Восстановлено файлов: " + restored + ". Перезапусти Steam для применения.");
    }

    static void FixApps()
    {
        string backupDir = GetBackupDir();
        if (!dryRun)
        {
            try { if (!Directory.Exists(backupDir)) Directory.CreateDirectory(backupDir); } catch { }
        }

        bool useProxy = proxyOn && IsProxyAlive();
        int fixedOk = 0; int failed = 0;
        foreach (string appId in brokenApps)
        {
            W("");
            if (hubcapKeyOk)
            {
                W("[" + GetAppDisplay(appId) + "] Запрашиваю Hubcap...");
                string url = "https://hubcapmanifest.com/api/v1/manifest/" + appId;
                int code = 0; string err = "";
                byte[] data = FetchArchive(url, useProxy, out code, out err);
                bool done = false;
                if (data == null)
                {
                    Err("[" + GetAppDisplay(appId) + "] Hubcap: " + (code > 0 ? "HTTP " + code : "FAIL " + err));
                    if (code == 401) Warn("    Ключ Hubcap не принят (просрочен/неверный).");
                    if (code == 429 || code == 403) Warn("    Лимит запросов Hubcap исчерпан или нет доступа к игре.");
                }
                else if (data.Length < 100 || data[0] != 0x50 || data[1] != 0x4B)
                {
                    Err("[" + GetAppDisplay(appId) + "] Ответ Hubcap не похож на ZIP-архив.");
                }
                else
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "ltfix_" + appId + "_" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Directory.CreateDirectory(tmp);
                        string zip = Path.Combine(tmp, "m.zip");
                        File.WriteAllBytes(zip, data);
                        string ext = Path.Combine(tmp, "x");
                        Directory.CreateDirectory(ext);
                        int nLua; int nMan;
                        ExtractArchiveSafe(zip, ext, out nLua, out nMan, backupDir);
                        if (nLua > 0)
                        {
                            if (dryRun) Warn("[" + GetAppDisplay(appId) + "] [dry-run] установил бы: lua=" + nLua + ", manifest=" + nMan);
                            else Ok("[" + GetAppDisplay(appId) + "] установлено: lua=" + nLua + ", manifest=" + nMan);
                            done = true;
                        }
                        else
                        {
                            Err("[" + GetAppDisplay(appId) + "] В архиве Hubcap нет .lua.");
                        }
                    }
                    catch (Exception ex)
                    {
                        Err("[" + GetAppDisplay(appId) + "] Ошибка распаковки/записи: " + ex.Message);
                    }
                    finally
                    {
                        try { Directory.Delete(tmp, true); } catch { }
                    }
                }
                if (done) { fixedOk++; continue; }
                Warn("[" + GetAppDisplay(appId) + "] Пробую запасной способ: закрепить текущий установленный билд (без Hubcap)...");
                if (PinInstalledBuild(appId, backupDir)) fixedOk++; else failed++;
            }
            else
            {
                W("[" + GetAppDisplay(appId) + "] Hubcap-ключа нет: закрепляю текущий установленный билд (ошибка уйдёт, версия останется текущей)...");
                if (PinInstalledBuild(appId, backupDir)) fixedOk++; else failed++;
            }
        }
        W("");
        if (fixedOk > 0)
        {
            if (dryRun)
            {
                Warn("[dry-run] Было бы исправлено игр: " + fixedOk + (failed > 0 ? ", с ошибками: " + failed : "") + ". Изменения не записывались.");
                return;
            }
            Ok("Исправлено игр: " + fixedOk + (failed > 0 ? ", с ошибками: " + failed : ""));
            Console.Write("Перезапустить Steam сейчас, чтобы применить? [Y/n]: ");
            string ans = Console.ReadLine();
            if (ans == null || !ans.Trim().StartsWith("n", StringComparison.OrdinalIgnoreCase))
            {
                RestartSteam();
            }
            else
            {
                W("Файлы установлены. Перезапусти Steam вручную.");
            }
        }
        else
        {
            Warn("Ничего не исправлено.");
        }
    }

    static string Q(string s) { return "\"" + s.Replace("\"", "\\\"") + "\""; }

    static HRes CurlGet(string url, string auth, string proxy, int timeoutSec, bool needBody)
    {
        HRes r = new HRes();
        r.ViaProxy = !string.IsNullOrEmpty(proxy);
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            StringBuilder a = new StringBuilder();
            a.Append("-sS -L -m " + timeoutSec + " -w " + Q("\\n%{http_code}"));
            if (!needBody) a.Append(" -o NUL");
            if (!string.IsNullOrEmpty(proxy)) a.Append(" -x " + Q(proxy));
            if (!string.IsNullOrEmpty(auth)) a.Append(" -H " + Q("Authorization: " + auth));
            a.Append(" " + Q(url));
            ProcessStartInfo psi = new ProcessStartInfo(curlExe, a.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd();
                string errout = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutSec * 1000 + 3000)) { try { p.Kill(); } catch { } }
                sw.Stop();
                r.Ms = sw.ElapsedMilliseconds;
                int idx = outp.LastIndexOf('\n');
                string codeStr = idx >= 0 ? outp.Substring(idx + 1).Trim() : outp.Trim();
                r.Body = idx >= 0 ? outp.Substring(0, idx) : "";
                int code;
                if (int.TryParse(codeStr, out code) && code > 0)
                {
                    r.Code = code;
                    r.Ok = true;
                }
                else
                {
                    r.Ok = false;
                    string e = errout.Trim();
                    r.Err = e.Length > 60 ? e.Substring(0, 60) : e;
                    if (r.Err == "") r.Err = "timeout";
                }
                return r;
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            r.Ms = sw.ElapsedMilliseconds;
            r.Ok = false;
            r.Err = ex.GetType().Name;
            return r;
        }
    }

    static HRes GetText(string url, string auth, bool viaProxy, int timeoutSec)
    {
        if (curlExe != "") return CurlGet(url, auth, viaProxy ? proxyUrl : "", timeoutSec, true);
        return Request(url, viaProxy, auth, timeoutSec * 1000);
    }

    static int CurlDownload(string url, string auth, string proxy, string outFile, int timeoutSec)
    {
        try
        {
            StringBuilder a = new StringBuilder();
            a.Append("-sS -L -m " + timeoutSec + " -o " + Q(outFile) + " -w " + Q("%{http_code}"));
            if (!string.IsNullOrEmpty(proxy)) a.Append(" -x " + Q(proxy));
            if (!string.IsNullOrEmpty(auth)) a.Append(" -H " + Q("Authorization: " + auth));
            a.Append(" " + Q(url));
            ProcessStartInfo psi = new ProcessStartInfo(curlExe, a.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutSec * 1000 + 3000)) { try { p.Kill(); } catch { } }
                int code;
                if (int.TryParse(outp.Trim(), out code)) return code;
                return 0;
            }
        }
        catch { return 0; }
    }

    static byte[] FetchArchive(string url, bool useProxy, out int code, out string err)
    {
        code = 0; err = "";
        string auth = "Bearer " + hubcapKey;
        if (curlExe != "")
        {
            string tmp = Path.Combine(Path.GetTempPath(), "ltdl_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                if (useProxy) code = CurlDownload(url, auth, proxyUrl, tmp, 60);
                if (!useProxy || code == 0) code = CurlDownload(url, auth, "", tmp, 60);
                if (code == 200 && File.Exists(tmp)) return File.ReadAllBytes(tmp);
                if (code == 0) err = "timeout";
                return null;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        byte[] data = null;
        if (useProxy) data = DownloadBytes(url, auth, true, out code, out err);
        if (data == null && (code == 0 || !useProxy)) data = DownloadBytes(url, auth, false, out code, out err);
        return data;
    }

    static string[] ReadAllLinesShared(string path)
    {
        List<string> lines = new List<string>();
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
        {
            string s;
            while ((s = sr.ReadLine()) != null) lines.Add(s);
        }
        return lines.ToArray();
    }

    static byte[] DownloadBytes(string url, string auth, bool viaProxy, out int code, out string err)
    {
        code = 0; err = "";
        try
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 60000;
            req.ReadWriteTimeout = 60000;
            req.UserAgent = "LuaToolsDoctor/1.0";
            if (viaProxy) req.Proxy = new WebProxy(proxyUrl); else req.Proxy = null;
            if (!string.IsNullOrEmpty(auth)) req.Headers["Authorization"] = auth;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                code = (int)resp.StatusCode;
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    return ms.ToArray();
                }
            }
        }
        catch (WebException we)
        {
            if (we.Response != null)
            {
                try { code = (int)((HttpWebResponse)we.Response).StatusCode; } catch { }
                if (code == 0) err = we.Status.ToString();
            }
            else err = we.Status.ToString();
            return null;
        }
        catch (Exception ex)
        {
            err = ex.GetType().Name;
            return null;
        }
    }

    static void RestartSteam()
    {
        string exe = Path.Combine(steamDir, "steam.exe");
        if (!File.Exists(exe)) { Warn("steam.exe не найден, перезапусти Steam сам."); return; }
        W("Закрываю Steam...");
        try { Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = true }); } catch { }
        Thread.Sleep(5000);
        try
        {
            foreach (Process p in Process.GetProcessesByName("steam"))
            {
                try { p.Kill(); } catch { }
            }
        }
        catch { }
        for (int i = 0; i < 20; i++)
        {
            if (Process.GetProcessesByName("steam").Length == 0) break;
            Thread.Sleep(1000);
        }
        Thread.Sleep(1000);
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); Ok("Steam перезапущен. Через 15-30 сек ошибка уйдёт."); }
        catch (Exception ex) { Warn("Не удалось запустить Steam: " + ex.Message); }
    }

    static void SaveReport()
    {
        try
        {
            string exeDir = "";
            try { exeDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }
            string path = Path.Combine(string.IsNullOrEmpty(exeDir) ? Path.GetTempPath() : exeDir, "LuaToolsDoctor-report.txt");
            File.WriteAllText(path, report.ToString(), Encoding.UTF8);
            W("");
            Ok("Отчёт сохранён: " + path);
        }
        catch { }
    }
}
