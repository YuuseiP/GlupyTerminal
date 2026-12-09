// 游戏 TCP 连接走本机代理（Clash 混合端口，SOCKS5）。
// 背景：不开 TUN 时，Clash 只接到走系统代理的 HTTP(S) 请求；游戏主连接（TCPNet，TcpClient.ConnectAsync）和
// 断网检测（NetworkConnectivityMonitor 每 4.9 秒 TCP 连 www.google.com / www.apple.com / 1.1.1.1 的 80 端口）都是直连。
// 这里用 Harmony 接管 TcpClient 的建连：先连本机代理，再用 SOCKS5 CONNECT 到原目标（域名交给代理解析，避开 DNS 污染）。
// 代理端口不通时（Clash 没开）照原样直连。只改建连，不读写任何游戏数据。C# 5。
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

[BepInPlugin("local.browndust.netproxy", "GameNetProxy", "1.0.0")]
public sealed class GameNetProxy : BaseUnityPlugin
{
    internal static ManualLogSource Log;
    internal static bool Enabled;
    internal static string ConfiguredAddress;
    internal static int HandshakeTimeoutMs;
    internal static bool LogEach;

    void Awake()
    {
        Log = Logger;
        Enabled = Config.Bind("Proxy", "Enabled", false, "游戏的 TCP 连接（主服务器、断网检测）经本机代理转发；代理端口不通时自动直连。默认关：只有需要让游戏走本机代理（如 Clash 不开 TUN）时才打开").Value;
        ConfiguredAddress = (Config.Bind("Proxy", "Address", "", "代理地址 host:port（SOCKS5 或 Clash 混合端口）。留空 = 跟随系统代理（须是本机地址），系统代理没开时用 127.0.0.1:7890").Value ?? "").Trim();
        HandshakeTimeoutMs = Math.Max(1000, Math.Min(60000, Config.Bind("Proxy", "HandshakeTimeoutMs", 10000, "连上代理后等待 SOCKS5 握手完成的最长毫秒数").Value));
        LogEach = Config.Bind("Proxy", "LogEveryConnection", false, "每次建连都写日志；关掉时同一目标只记第一次").Value;
        if (!Enabled) { Log.LogInfo("游戏连接代理：已关闭"); return; }
        try
        {
            var harmony = new Harmony("local.browndust.netproxy");
            var t = typeof(TcpClient);
            int n = 0;
            n += PatchOne(harmony, t.GetMethod("ConnectAsync", new[] { typeof(string), typeof(int) }), "PrefixAsyncHost");
            n += PatchOne(harmony, t.GetMethod("ConnectAsync", new[] { typeof(IPAddress), typeof(int) }), "PrefixAsyncAddress");
            n += PatchOne(harmony, t.GetMethod("ConnectAsync", new[] { typeof(IPAddress[]), typeof(int) }), "PrefixAsyncAddresses");
            n += PatchOne(harmony, t.GetMethod("Connect", new[] { typeof(string), typeof(int) }), "PrefixSyncHost");
            n += PatchOne(harmony, t.GetMethod("Connect", new[] { typeof(IPEndPoint) }), "PrefixSyncEndPoint");
            Log.LogInfo("游戏连接代理：已接管 TcpClient 建连 " + n + " 处，代理 " + NetProxyCore.DescribeProxy());
        }
        catch (Exception e) { Log.LogError("游戏连接代理：挂钩失败，保持直连：" + e); }
    }

    static int PatchOne(Harmony harmony, MethodInfo target, string prefix)
    {
        if (target == null) { Log.LogWarning("游戏连接代理：找不到要接管的方法（" + prefix + "）"); return 0; }
        harmony.Patch(target, new HarmonyMethod(typeof(NetProxyPatches).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)));
        return 1;
    }
}

static class NetProxyPatches
{
    // 返回 false = 已由代理接管，跳过原方法；true = 照原样直连。任何意外都回落直连。
    static bool PrefixAsyncHost(TcpClient __instance, string __0, int __1, ref Task __result)
    {
        return Begin(__instance, __0, null, __1, ref __result);
    }

    static bool PrefixAsyncAddress(TcpClient __instance, IPAddress __0, int __1, ref Task __result)
    {
        return Begin(__instance, null, __0, __1, ref __result);
    }

    static bool PrefixAsyncAddresses(TcpClient __instance, IPAddress[] __0, int __1, ref Task __result)
    {
        if (__0 == null || __0.Length == 0) return true;
        return Begin(__instance, null, __0[0], __1, ref __result);
    }

    static bool PrefixSyncHost(TcpClient __instance, string __0, int __1)
    {
        IPEndPoint proxy;
        if (!NetProxyCore.ShouldProxy(__instance, __0, null, out proxy)) return true;
        NetProxyCore.ConnectVia(__instance, proxy, __0, null, __1);
        return false;
    }

    static bool PrefixSyncEndPoint(TcpClient __instance, IPEndPoint __0)
    {
        if (__0 == null) return true;
        IPEndPoint proxy;
        if (!NetProxyCore.ShouldProxy(__instance, null, __0.Address, out proxy)) return true;
        NetProxyCore.ConnectVia(__instance, proxy, null, __0.Address, __0.Port);
        return false;
    }

    static bool Begin(TcpClient client, string host, IPAddress address, int port, ref Task result)
    {
        IPEndPoint proxy;
        if (!NetProxyCore.ShouldProxy(client, host, address, out proxy)) return true;
        result = Task.Run(new Action(delegate { NetProxyCore.ConnectVia(client, proxy, host, address, port); }));
        return false;
    }
}

static class NetProxyCore
{
    static readonly object Gate = new object();
    static IPEndPoint cachedProxy;
    static bool cachedAlive;
    static DateTime checkedAt = DateTime.MinValue;
    static bool reported;
    static readonly HashSet<string> Logged = new HashSet<string>();
    static readonly FieldInfo ActiveField = typeof(TcpClient).GetField("m_Active", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static string DescribeProxy()
    {
        IPEndPoint ep = ResolveProxy();
        return ep == null ? "（地址无效）" : ep + (GameNetProxy.ConfiguredAddress == "" ? "（跟随系统代理）" : "（手动设置）");
    }

    internal static bool ShouldProxy(TcpClient client, string host, IPAddress address, out IPEndPoint proxy)
    {
        proxy = null;
        try
        {
            if (client == null || client.Client == null || client.Connected) return false;
            if (client.Client.AddressFamily != AddressFamily.InterNetwork) return false;
            if (host != null)
            {
                IPAddress parsed;
                if (IPAddress.TryParse(host, out parsed)) address = parsed;
                else if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (address != null && IsLocal(address)) return false;
            proxy = AliveProxy();
            return proxy != null;
        }
        catch (Exception e)
        {
            GameNetProxy.Log.LogWarning("游戏连接代理：判断失败，本次直连：" + e.Message);
            return false;
        }
    }

    // 代理是否在线：每 3 秒最多探一次本机端口，避免 Clash 没开时每次建连都卡等待。
    static IPEndPoint AliveProxy()
    {
        lock (Gate)
        {
            if ((DateTime.UtcNow - checkedAt).TotalSeconds < 3) return cachedAlive ? cachedProxy : null;
            checkedAt = DateTime.UtcNow;
            IPEndPoint ep = ResolveProxy();
            bool alive = false;
            if (ep != null)
            {
                try
                {
                    using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                    {
                        IAsyncResult ar = probe.BeginConnect(ep, null, null);
                        alive = ar.AsyncWaitHandle.WaitOne(300) && probe.Connected;
                        if (!alive) probe.Close();
                    }
                }
                catch { alive = false; }
            }
            bool changed = alive != cachedAlive || !object.Equals(ep, cachedProxy) || !reported;
            reported = true;
            if (changed)
                GameNetProxy.Log.LogInfo(alive ? "游戏连接代理：代理 " + ep + " 在线，TCP 连接改走代理" : "游戏连接代理：代理 " + (ep == null ? "（地址无效）" : ep.ToString()) + " 不通，暂时直连");
            cachedProxy = ep;
            cachedAlive = alive;
            return alive ? ep : null;
        }
    }

    static IPEndPoint ResolveProxy()
    {
        string text = GameNetProxy.ConfiguredAddress;
        if (text == "") text = SystemProxy() ?? "127.0.0.1:7890";
        int colon = text.LastIndexOf(':');
        int port;
        IPAddress ip;
        if (colon <= 0 || !int.TryParse(text.Substring(colon + 1), out port) || port <= 0 || port > 65535) return null;
        string host = text.Substring(0, colon).Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1";
        if (!IPAddress.TryParse(host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        return new IPEndPoint(ip, port);
    }

    // 系统代理（WinINet 注册表）：ProxyEnable=1 且地址在本机时采用；格式可能是 host:port 或 http=..;https=..;socks=..
    static string SystemProxy()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (key == null) return null;
                object enable = key.GetValue("ProxyEnable");
                string server = key.GetValue("ProxyServer") as string;
                if (enable == null || Convert.ToInt32(enable) != 1 || string.IsNullOrEmpty(server)) return null;
                string pick = null;
                foreach (string part in server.Split(new[] { ';' }))
                {
                    string p = part.Trim();
                    if (p == "") continue;
                    int eq = p.IndexOf('=');
                    if (eq < 0) { if (pick == null) pick = p; continue; }
                    string scheme = p.Substring(0, eq).Trim().ToLowerInvariant();
                    string value = p.Substring(eq + 1).Trim();
                    if (scheme == "socks") { pick = value; break; }
                    if (pick == null) pick = value;
                }
                if (pick == null) return null;
                if (pick.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) pick = pick.Substring(7);
                string host = pick.Substring(0, Math.Max(0, pick.LastIndexOf(':')));
                if (host != "127.0.0.1" && !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return null;
                return pick;
            }
        }
        catch { return null; }
    }

    static bool IsLocal(IPAddress a)
    {
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal;
        byte[] b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    // 连上代理后做 SOCKS5 无认证 CONNECT；成功后 TcpClient 和直连一样可 GetStream 收发。
    internal static void ConnectVia(TcpClient client, IPEndPoint proxy, string host, IPAddress address, int port)
    {
        string target = (host ?? address.ToString()) + ":" + port;
        Socket s = client.Client;
        int oldRecv = s.ReceiveTimeout, oldSend = s.SendTimeout;
        try
        {
            s.Connect(proxy);
            s.ReceiveTimeout = GameNetProxy.HandshakeTimeoutMs;
            s.SendTimeout = GameNetProxy.HandshakeTimeoutMs;
            s.Send(new byte[] { 5, 1, 0 });
            byte[] hello = ReadExact(s, 2);
            if (hello[0] != 5 || hello[1] != 0) throw new SocketException((int)SocketError.ProtocolNotSupported);
            var req = new List<byte> { 5, 1, 0 };
            if (host != null && address == null)
            {
                IPAddress parsed;
                if (IPAddress.TryParse(host, out parsed)) address = parsed;
            }
            if (address != null)
            {
                req.Add((byte)(address.AddressFamily == AddressFamily.InterNetworkV6 ? 4 : 1));
                req.AddRange(address.GetAddressBytes());
            }
            else
            {
                byte[] name = Encoding.ASCII.GetBytes(host);
                if (name.Length > 255) throw new ArgumentException("域名过长：" + host);
                req.Add(3);
                req.Add((byte)name.Length);
                req.AddRange(name);
            }
            req.Add((byte)(port >> 8));
            req.Add((byte)(port & 0xFF));
            s.Send(req.ToArray());
            byte[] head = ReadExact(s, 4);
            if (head[0] != 5) throw new SocketException((int)SocketError.ProtocolNotSupported);
            if (head[1] != 0) throw new SocketException((int)MapReply(head[1]));
            int rest = head[3] == 1 ? 4 : head[3] == 4 ? 16 : head[3] == 3 ? ReadExact(s, 1)[0] : -1;
            if (rest < 0) throw new SocketException((int)SocketError.ProtocolNotSupported);
            ReadExact(s, rest + 2);
            if (ActiveField != null) ActiveField.SetValue(client, true);
            Note(target, "经代理 " + proxy + " 连接 " + target);
        }
        catch (Exception e)
        {
            GameNetProxy.Log.LogWarning("游戏连接代理：经 " + proxy + " 连 " + target + " 失败：" + e.Message);
            throw;
        }
        finally
        {
            try { s.ReceiveTimeout = oldRecv; s.SendTimeout = oldSend; } catch { }
        }
    }

    static byte[] ReadExact(Socket s, int count)
    {
        byte[] buffer = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = s.Receive(buffer, got, count - got, SocketFlags.None);
            if (n <= 0) throw new SocketException((int)SocketError.ConnectionReset);
            got += n;
        }
        return buffer;
    }

    static SocketError MapReply(byte rep)
    {
        switch (rep)
        {
            case 3: return SocketError.NetworkUnreachable;
            case 4: return SocketError.HostUnreachable;
            case 5: return SocketError.ConnectionRefused;
            case 6: return SocketError.TimedOut;
            default: return SocketError.SocketError;
        }
    }

    static void Note(string target, string message)
    {
        bool first;
        lock (Gate) first = Logged.Add(target);
        if (first || GameNetProxy.LogEach) GameNetProxy.Log.LogInfo("游戏连接代理：" + message);
    }
}
