using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using Newtonsoft.Json;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

[BepInPlugin("local.browndust.snapshot", "AccountSnapshot", CaptureVersion)]
[BepInProcess("BrownDust II.exe")]
public sealed class AccountSnapshot : BaseUnityPlugin
{
    const string CaptureVersion = "1.3.5";
    const string Stats = "ὤὮὪὯὠὦὤὮὤὫὧ";
    const string Gear = "ὭὭὡὥὠὭὬὥὫὪὥ";
    const string Account = "ὪὮὣὫὮὮὣὩὥὯὠ";
    const string CostumeData = "ὥὩὭὯὯὠὤὦὩὣὯ";
    const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static Assembly clientAssembly;
    internal static Assembly Client
    {
        get
        {
            if (clientAssembly == null) clientAssembly = FindClientAssembly();
            return clientAssembly;
        }
    }

    static Assembly FindClientAssembly()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (assembly != null && assembly.GetName().Name == "Assembly-CSharp") return assembly;
            }
            catch { }
        }
        return null;
    }

    static readonly Dictionary<string, MethodInfo> Methods = new Dictionary<string, MethodInfo>();
    readonly List<Component> startedComponents = new List<Component>();
    string folder;
    float next;
    string stable;
    int passes;
    bool captured;
    int stateHash;
    // 助手 0.6.12：不再每 60 秒自动重采。整份重算在主线程要 1～2 秒（12-07 实测刷图时每分钟卡一次），
    // 进游戏后的首份存档之外，只在三种请求下重采：request.snapshot（手动快照，存档）、RefreshAsked（一键日常）、
    // request.refresh（终端窗口切到前台时放的轻量请求，见 Capture）
    // 助手 0.6.9：一键日常要终端尽快按新装备重算分解清单时置 true（每日免费招募抽到装备后、每日分解发现清单没覆盖的新装备时），
    // 下一次采集（3 秒一轮）状态有变就马上更新 latest-snapshot.js（不存档）；状态没变或更新完就清掉
    internal static bool RefreshAsked;
    // 助手 0.6.10：终端状态栏「手动快照」放了 request.snapshot 时置 true，助手（GachaLog.TickGacha）看到就顺带同步一次招募记录，
    // 让抽卡记录和快照差不多同一时刻；清掉由助手做
    internal static bool GachaAsked;

    static int MixState<T>(int seed, IEnumerable<T> values)
    {
        unchecked
        {
            foreach (var value in values) seed = seed * 31 + EqualityComparer<T>.Default.GetHashCode(value);
            return seed;
        }
    }

    // 存档快照只留最近 KeepArchives 份（0.1.0 起，用户定为 3 份；每份约 10 MB）。页面读的是 latest-snapshot.js，不依赖旧存档。
    const int KeepArchives = 3;
    void PruneArchives(string folder)
    {
        try
        {
            var old = Directory.GetFiles(folder, "account-*.json").OrderByDescending(file => Path.GetFileName(file), StringComparer.Ordinal).Skip(KeepArchives).ToList();
            foreach (var file in old)
            {
                try { File.Delete(file); } catch (Exception error) { Logger.LogWarning("删除旧快照失败：" + file + "：" + error.Message); }
            }
            if (old.Count > 0) Logger.LogInfo("已删除 " + old.Count + " 份旧快照存档，保留最近 " + KeepArchives + " 份");
        }
        catch (Exception error) { Logger.LogWarning("清理旧快照失败：" + error.Message); }
    }

    static void RemoveRequest(string path)
    {
        try { File.Delete(path); } catch { }
    }

    static void PublishFile(string path, string contents)
    {
        string staging = path + ".tmp";
        File.WriteAllText(staging, contents);
        ReplaceFile(staging, path);
    }

    // 插件里所有「临时文件 → 正式文件」的替换都走这里。目标被别的进程短暂占用（终端读、F10 助手读）时
    // File.Replace 会报 IOException（1175 无法删除要被替换的文件）或 UnauthorizedAccessException，隔一会儿再试。
    // 可能在 Unity 主线程上：最多 10 次、间隔 40ms，合计最多等约 0.36 秒。最后一次仍失败：记一行带路径的日志，原样抛出。
    internal static BepInEx.Logging.ManualLogSource FileLog;
    internal static void ReplaceFile(string staging, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
                return;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                if (attempt >= 10)
                {
                    if (FileLog != null) FileLog.LogWarning("写文件失败（已重试 " + attempt + " 次）：" + path + "：" + error.Message);
                    try { File.Delete(staging); } catch { }
                    throw;
                }
                System.Threading.Thread.Sleep(40);
            }
        }
    }

    void PublishLatest(string name, object snapshot)
    {
        var settings = new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeHtml };
        string fileName = JsonConvert.SerializeObject(name, settings);
        string data = JsonConvert.SerializeObject(snapshot, Formatting.None, settings);
        PublishFile(Path.Combine(folder, "latest-snapshot.js"), "globalThis.BD2ReceiveSnapshot?.(" + data + "," + fileName + ");\n");
        PublishFile(Path.Combine(folder, "latest-stamp.js"), "globalThis.BD2ReceiveStamp?.(" + fileName + ");\n");
    }

    // 硬规则（2026-12-03 故障后加固）：Awake 守卫段和 VersionGuard / PluginHost 不得引用含游戏类型字段的类的非 const 成员，
    // 也不得引用任何游戏程序集类型（Assembly-CSharp / Proto.*）；Mono JIT 编译 Awake 时会加载直接引用的类型，一旦游戏改名就会在进 Awake 前抛 TypeLoadException。
    // 所有功能初始化放在标记了 NoInlining 的 StartFeatures 里，并由 Awake 用 try/catch 包住；出错时回滚已挂组件 / Harmony 补丁并弹出 VersionGuard。
    void Awake()
    {
        // 助手组件不挂在 BepInEx 管理对象上：2.40.15 客户端（没装 BDX 时）启动第 0 帧就把管理对象清掉，挂在上面的每帧逻辑全停、也不报错。
        // 改挂到插件自己建的隐藏对象（PluginHost），快照也由它每帧调用；建不成才退回管理对象。
        FileLog = Logger;
        var host = PluginHost.Launch(gameObject, Logger);
        // 只动 Unity 的 QualitySettings、不碰游戏代码，所以放在客户端版本核对之前：版本没适配时也照样生效
        var forceVSyncOff = Config.Bind("Display", "ForceVSyncOff", false, "强制关闭垂直同步（vSyncCount = 0，帧率上限仍照游戏设置）。12-03 实测：窗口化、两块屏刷新率不同（300 Hz + 60 Hz）时，游戏的垂直同步档卡不住帧率（138～257 帧/秒），画面约 2～3 倍速；关掉则完全照游戏设置");
        PluginHost.ForceVSyncOff = forceVSyncOff.Value;
        forceVSyncOff.SettingChanged += delegate { PluginHost.ForceVSyncOff = forceVSyncOff.Value; };
        folder = Config.Bind("Export", "Directory", Path.Combine(Paths.GameRootPath, "AccountSnapshots"), "本地快照目录").Value;
        var hotkey = Config.Bind("Assistant", "Hotkey", KeyCode.F10, "格鲁菲终端 F10 面板显示 / 隐藏的按键（F8 是 MOD 设置、F9 是换皮插件、F11 是自动钓鱼，冲突时改这里，如 Insert、Home）");
        if (hotkey.Value == KeyCode.F9 || hotkey.Value == KeyCode.F8) hotkey.Value = KeyCode.F10; // 旧版默认值与其它插件冲突，自动迁移
        var dailyHotkey = Config.Bind("Daily", "Hotkey", KeyCode.F7, "一键日常开始 / 停止的按键（F10 面板「日常」页和格鲁菲终端「日常」页也能开始）");
        var fishHotkey = Config.Bind("Fishing", "Hotkey", KeyCode.F11, "自动钓鱼开 / 关的按键（只在钓鱼场景有效；格鲁菲终端 F10 面板的「钓鱼」页也能开关）");
        // 客户端版本核对（ClientLock 由 tools/snapshot.ps1 编译时从核对过哈希的 DLL 读出）：不符就什么都不挂，只弹窗说明（VersionGuard.cs）
        var clientAssembly = Client;
        string client = clientAssembly == null || clientAssembly.ManifestModule == null
            ? "未找到 Assembly-CSharp"
            : clientAssembly.ManifestModule.ModuleVersionId.ToString();
        if (client != ClientLock.Mvid)
        {
            Logger.LogError("客户端版本未适配（插件适配 " + ClientLock.Mvid + "，当前 " + client + "）：快照与 F7 / F10 / F11 全部停用");
            VersionGuard.Keys = new[] { hotkey.Value, dailyHotkey.Value, fishHotkey.Value };
            host.AddComponent<VersionGuard>().Init(folder, client, Logger);
            enabled = false;
            return;
        }
        try
        {
            StartFeatures(host, hotkey, dailyHotkey, fishHotkey);
        }
        catch (Exception error)
        {
            Logger.LogError("插件初始化失败，快照与 F7 / F10 / F11 全部停用：\n" + error.ToString());
            CleanupFailedStart(host);
            VersionGuard.Keys = new[] { hotkey.Value, dailyHotkey.Value, fishHotkey.Value };
            host.AddComponent<VersionGuard>().Init(folder, client, Logger, FormatFailure(error));
            enabled = false;
            return;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void StartFeatures(
        GameObject host,
        BepInEx.Configuration.ConfigEntry<KeyCode> hotkey,
        BepInEx.Configuration.ConfigEntry<KeyCode> dailyHotkey,
        BepInEx.Configuration.ConfigEntry<KeyCode> fishHotkey)
    {
        startedComponents.Clear();
        GearAssistant.Hotkey = hotkey.Value;
        GearAssistant.DailyHotkey = dailyHotkey.Value;
        var gear = host.AddComponent<GearAssistant>();
        startedComponents.Add(gear);
        gear.Init(folder, Logger);
        var fishLoop = Config.Bind("Fishing", "LoopCasting", true, "钓完一条后自动抛下一竿；关掉则每次只钓一竿");
        var fishSell = Config.Bind("Fishing", "AutoSell", true, "鱼箱满了自动整理：先锁定要保留的鱼、解锁不该留却上了锁的鱼，再卖掉其余的鱼，然后继续钓；关掉则鱼箱满了就停");
        // 列表形式让 F8 窗口画成下拉框（自由输入框在删空时会反复报 FormatException）；不在列表里的值退回第一项 4
        var fishKeep = Config.Bind("Fishing", "KeepGrade", 4, new BepInEx.Configuration.ConfigDescription(
            "品阶不低于此值的鱼才可能保留：4 = 只留传说、2 = 稀有及以上、1 = 所有品阶；KeepExtremeOnly 开着时还要尺寸带 MAX / MIN 标记",
            new BepInEx.Configuration.AcceptableValueList<int>(4, 2, 1)));
        var fishExtreme = Config.Bind("Fishing", "KeepExtremeOnly", true, "品阶够的鱼里只锁定尺寸带 MAX / MIN 标记的（尺寸达到该鱼的最大值或最小值），同一种鱼 MAX、MIN 各只留一条，其余同品阶的鱼和重复的都卖掉；关掉则品阶够的一律保留");
        var fishUnlock = Config.Bind("Fishing", "UnlockBelowKeep", true, "整理鱼箱时，不该保留却已上锁的鱼（包括手动锁的）先解锁再卖掉；关掉则已上锁的鱼一律不卖");
        var fishBait = Config.Bind("Fishing", "UseBait", true, "抛竿前饵团效果没了就自动用一个（和点钓鱼界面的饵团按钮同一函数，不弹确认框）");
        var fishBuy = Config.Bind("Fishing", "BuyBait", 10, new BepInEx.Configuration.ConfigDescription(
            "饵团用完时去钓鱼商店买多少个；0 = 不买。只用钓鱼币，不花钻石；受限购次数和钓鱼币余额限制，买不了就不用饵团接着钓",
            new BepInEx.Configuration.AcceptableValueList<int>(10, 0, 5, 20, 50, 100)));
        var fishBack = Config.Bind("Fishing", "ReturnOnTimeUp", true, "钓点有房间时长，到点后游戏会提示「游戏时间结束」并把人送回码头；开着时自动关掉提示、回到原来的钓点接着钓（和钓点「移动」按钮同一函数）；关掉则到点就停");
        // 每次改设置（包括游戏里 F8 窗口改的）立即生效，不用重开游戏
        EventHandler applyFishing = delegate
        {
            FishingAssistant.Hotkey = fishHotkey.Value;
            FishingAssistant.LoopCasting = fishLoop.Value;
            FishingAssistant.AutoSell = fishSell.Value;
            int keep = fishKeep.Value;
            FishingAssistant.KeepGrade = keep <= 1 ? 1 : keep >= 4 ? 4 : keep;
            FishingAssistant.KeepExtremeOnly = fishExtreme.Value;
            FishingAssistant.UnlockBelowKeep = fishUnlock.Value;
            FishingAssistant.UseBait = fishBait.Value;
            FishingAssistant.BuyBait = Math.Max(0, Math.Min(100, fishBuy.Value));
            FishingAssistant.ReturnOnTimeUp = fishBack.Value;
        };
        applyFishing(null, EventArgs.Empty);
        var fishing = host.AddComponent<FishingAssistant>();
        startedComponents.Add(fishing);
        fishing.Init(Logger);
        dailyHotkey.SettingChanged += delegate { GearAssistant.DailyHotkey = dailyHotkey.Value; };
        fishHotkey.SettingChanged += applyFishing;
        fishLoop.SettingChanged += applyFishing;
        fishSell.SettingChanged += applyFishing;
        fishKeep.SettingChanged += applyFishing;
        fishExtreme.SettingChanged += applyFishing;
        fishUnlock.SettingChanged += applyFishing;
        fishBait.SettingChanged += applyFishing;
        fishBuy.SettingChanged += applyFishing;
        fishBack.SettingChanged += applyFishing;
        if (PluginHost.Hosted) PluginHost.Tick = Capture;
        Logger.LogInfo("初始化完成：快照、F10 助手、F7 一键日常、F11 钓鱼已挂在" + (PluginHost.Hosted ? "插件自己的对象上" : " BepInEx 管理对象上（自建对象失败）"));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void CleanupFailedStart(GameObject host)
    {
        var destroyed = new List<Component>();
        for (int i = startedComponents.Count - 1; i >= 0; i--)
        {
            var component = startedComponents[i];
            if (component == null) continue;
            destroyed.Add(component);
            try
            {
                var behaviour = component as Behaviour;
                if (behaviour != null) behaviour.enabled = false;
                Destroy(component);
            }
            catch (Exception error)
            {
                Logger.LogWarning("回滚组件失败：" + error.Message);
            }
        }
        startedComponents.Clear();
        if (host != null)
        {
            string[] names = { "FishingAssistant", "GearAssistant" };
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    var extra = host.GetComponent(names[i]);
                    if (extra == null || destroyed.Contains(extra)) continue;
                    var behaviour = extra as Behaviour;
                    if (behaviour != null) behaviour.enabled = false;
                    Destroy(extra);
                }
                catch { }
            }
        }
        PluginHost.Tick = null;
        string[] harmonyIds =
        {
            "local.browndust.gearassist",
            "local.browndust.gearassist.battle",
            "local.browndust.gearops",
            "local.browndust.daily",
            "local.browndust.fishing",
            "local.browndust.craft",
            "local.browndust.soulwager",
            "local.browndust.netproxy"
        };
        for (int i = 0; i < harmonyIds.Length; i++)
        {
            string id = harmonyIds[i];
            try { HarmonyLib.Harmony.UnpatchID(id); }
            catch (Exception error) { Logger.LogWarning("回滚 Harmony 补丁 " + id + " 失败：" + error.Message); }
        }
    }

    static string FormatFailure(Exception error)
    {
        if (error == null) return "未知错误";
        string message = (error.Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (error.InnerException != null)
        {
            string innerMessage = (error.InnerException.Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            string innerText = error.InnerException.GetType().Name + (innerMessage.Length > 0 ? ": " + innerMessage : "");
            message = message.Length > 0 ? message + " (" + innerText + ")" : innerText;
        }
        if (message.Length > 300) message = message.Substring(0, 300) + "...";
        string typeName = error.GetType().Name;
        return message.Length > 0 ? typeName + ": " + message : typeName;
    }

    void Update() { if (!PluginHost.Hosted) Capture(); }

    internal static object Call(string type, string name, params object[] arguments)
    {
        string key = type + ":" + name + ":" + arguments.Length;
        MethodInfo method;
        if (!Methods.TryGetValue(key, out method))
        {
            var candidates = Client.GetType(type, true).GetMethods(Static).Where(candidate => candidate.Name == name && candidate.GetParameters().Length == arguments.Length).ToArray();
            method = candidates.Length == 1 ? candidates[0] : candidates.Single(candidate => candidate.GetParameters().Select(parameter => parameter.ParameterType)
                .Zip(arguments, (parameter, argument) => argument == null || (parameter.IsByRef ? parameter.GetElementType() : parameter).IsInstanceOfType(argument)).All(matches => matches));
            Methods.Add(key, method);
        }
        return method.Invoke(null, arguments);
    }

    // 静态属性取值：属性名在反编译源码里看得见，getter 的混淆方法名看不见；12-03 客户端更新后这几处改按属性名取
    internal static object Prop(string type, string name)
    {
        var property = Client.GetType(type, true).GetProperty(name, Static);
        if (property == null) throw new MissingMemberException(type, name);
        return property.GetValue(null, null);
    }

    internal static string Label(int id)
    {
        string text = (string)Call("ὢὦὢὥὣὭὤὩὯὬὨ", "ὣὪὡὢὥὭὨὥὪὭὩ", id);
        if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException("名称未就绪：" + id);
        return text;
    }

    static Dictionary<string, double> Panel(CharDBInfo character, object awake, List<CostumeDBInfo> costumes, int binding, List<EquipDBInfo> equipment = null)
    {
        var stats = new Dictionary<string, double>();
        var type = Client.GetType("ὦὫὨὡὢὦὫὢὩὭὤ", true);
        foreach (var stat in Enum.GetValues(type))
        {
            var value = (double)Call(Stats, "ὨὠὮὩὦὧὬὤὪὥὦ", stat, character.Id, character.Level,
                equipment, 0d, 0, Enum.ToObject(Client.GetType("ὤὨὡὠὮὣὦὩὮὤὮ"), 1),
                null, null, costumes, binding, null, awake, false);
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new InvalidDataException("角色属性无效");
            stats.Add(stat.ToString(), value);
        }
        stats["CST_CRITICALDAMAGERATE"] += (double)Call("ὫὠὠὯὥὡὦὤὫὮὠ", "ὢὮὥὦὤὩὣὫὨὪὩ", stats["CST_CRITICALCHANCE"], true);
        if (stats.Count != 9 || stats["CST_HEALTH"] <= 0) throw new InvalidDataException("角色面板不完整");
        return stats;
    }

    static Dictionary<string, double> Difference(Dictionary<string, double> after, Dictionary<string, double> before)
    {
        return after.ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value - before[pair.Key], 8));
    }

    static CostumeTable CostumeTableFor(int id)
    {
        return (CostumeTable)Call(CostumeData, "ὫὥὫὭὭὭὤὬὫὠὨ", id);
    }

    static object Costume(CostumeDBInfo costume)
    {
        var table = CostumeTableFor(costume.Id);
        var group = (CostumeNodeGroupTable)Call(CostumeData, "ὧὨὤὦὡὠὭὣὪὭὪ", costume.Id);
        var definitions = (List<CostumeNodeTable>)Call(CostumeData, "ὡὭὢὣὫὫὦὭὢὣὢ", costume.Id) ?? new List<CostumeNodeTable>();
        if (costume.PotentialId.Except(definitions.Select(node => node.Id)).Any() || costume.PotentialLockId.Except(costume.PotentialId).Any()
            || (group != null && group.IsActive != 0 && definitions.Count == 0)) throw new InvalidDataException("潜能树不完整：" + costume.Id);
        var nodes = definitions.OrderBy(node => node.Id).Select(node => new {
            node.Id, type = ((Define_CostumePotentialNodeType)node.NodeType).ToString(),
            unlocked = costume.PotentialId.Contains(node.Id), disabled = costume.PotentialLockId.Contains(node.Id),
            stat = ((Define_CharStatOption)node.StatType).ToString(), percent = node.StatType != 0 && (bool)Call(Stats, "ὤὪὬὮὡὭὠὬὮὧὬ", node.StatType), definition = node
        }).ToArray();
        return new { instance = costume.InvenIndex.ToString(), costume.Id, table.UseUniqueCharId, name = Label(table.CostumeNameTextId), costume.Level, costume.BurstLevel,
            treeActive = group != null && group.IsActive != 0, unlockedIds = costume.PotentialId.ToArray(), disabledIds = costume.PotentialLockId.ToArray(), nodes };
    }

    static object Character(CharDBInfo character, ILookup<int, CostumeDBInfo> byCharacter, ILookup<long, EquipDBInfo> byWearer)
    {
        var table = (CharTable)Call("ὠὤὫὠὪὢὭὢὯὫὬ", "ὦὬὣὢὤὥὯὣὬὦὪ", character.Id);
        var awake = Call("ὦὡὥὤὧὭὨὬὤὣὤ", "ὪὦὦὣὤὯὤὯὢὯὤ", character);
        var stats = Panel(character, awake, new List<CostumeDBInfo>(), 0);
        var owned = byCharacter[table.UniqueCharId].ToList();
        var binding = character.ConnectPotentialCostume;
        var scenarios = new List<object>();
        var marginal = new List<object>();
        var current = Panel(character, awake, owned, binding);
        Dictionary<string, double> liveNakedStats = null;
        Dictionary<string, double> liveEquippedStats = null;
        if (current["CST_HEALTH"] <= 0) throw new InvalidDataException("当前绑定面板无效：" + character.Id);
        if (character.Normal && !character.IsSupporter)
        {
            if (binding != 0 && !owned.Any(entry => entry.Id == binding)) throw new InvalidDataException("未收录的绑定服装：" + binding);
            liveNakedStats = Panel(character, awake, null, binding);
            liveEquippedStats = Panel(character, awake, null, binding, byWearer[character.InvenIndex].ToList());
            foreach (int target in new int[] { 0 }.Concat(owned.Select(entry => entry.Id)).Distinct())
            {
                var after = Panel(character, awake, owned, target);
                scenarios.Add(new { target, stats = after, delta = Difference(after, current), components = Components(table, character.Level, awake, owned, target) });
            }
            foreach (var outfit in owned)
            {
                var nodes = (List<CostumeNodeTable>)Call(CostumeData, "ὡὭὢὣὫὫὦὭὢὣὢ", outfit.Id);
                if (nodes == null) continue;
                foreach (var node in nodes.Where(entry => entry.NodeType == 1 || entry.NodeType == 2))
                {
                    int target = node.NodeType == 1 ? outfit.Id : binding;
                    var copy = outfit.Clone();
                    var simulation = owned.Select(entry => entry == outfit ? copy : entry).ToList();
                    copy.PotentialLockId.Remove(node.Id);
                    copy.PotentialId.Remove(node.Id);
                    var without = Panel(character, awake, simulation, target);
                    copy.PotentialId.Add(node.Id);
                    var withNode = Panel(character, awake, simulation, target);
                    marginal.Add(new { costume = outfit.Id, node = node.Id, target, delta = Difference(withNode, without) });
                }
            }
        }
        return new { instance = character.InvenIndex.ToString(), character.Id, table.UniqueCharId, element = ((Define_CharElementType)table.Element).ToString(), name = Label(table.CharNameTextId), character.Level, character.UseCostume, character.CostumeId, character.Normal, character.Temporary, character.IsSupporter, stats, currentStats = current, liveNakedStats, liveEquippedStats, binding, scenarios, marginal };
    }

    static double Part(object pair, string field)
    {
        return (double)pair.GetType().GetField(field).GetValue(pair);
    }

    static object Components(CharTable table, int level, object awake, List<CostumeDBInfo> costumes, int binding)
    {
        var components = new Dictionary<string, object>();
        foreach (var stat in Enum.GetValues(Client.GetType("ὦὫὨὡὢὦὫὢὩὭὤ", true)))
        {
            var baseValue = (double)Call("ὬὤὣὮὡὮὣὮὨὭὩ", "ὨὠὮὩὦὧὬὤὪὥὦ", stat, table, level);
            var collection = Call("ὯὣὢὣὨὩὪὭὭὥὪ", "ὢὪὢὠὢὬὬὢὮὭὪ", stat);
            var potential = Call(Stats, "ὫὤὬὩὦὭὥὤὥὣὥ", stat, table, costumes, binding, (Define_BattleModeType)0);
            var awakening = awake == null ? null : Call("ὪὧὥὨὢὥὦὯὬὡὢ", "ὮὮὣὥὪὩὫὭὥὤὯ", awake, table.UniqueCharId, stat);
            components.Add(stat.ToString(), new { baseValue, flat = Part(collection, "Item1") + Part(potential, "Item1") + (awakening == null ? 0 : Part(awakening, "Item1")),
                ratio = Part(collection, "Item2") + Part(potential, "Item2") + (awakening == null ? 0 : Part(awakening, "Item2")) });
        }
        return components;
    }

    static object Option(EquipDBInfo item, EquipOptionInfo option)
    {
        if (option == null || option.GroupId == 0) return null;
        var info = item.BaseInfo;
        var rank = info.Rank.Concat(new int[3]).ToArray();
        double value = (double)Call(Gear, "ὨὦὭὢὪὦὫὪὪὫὮ", option, info.Level, rank[0], rank[1], rank[2]);
        double baseValue = (double)Call(Gear, "ὨὦὭὢὪὦὫὪὪὫὮ", option, 0, 0, 0, 0);
        bool percent = (bool)Call(Stats, "ὤὪὬὮὡὭὠὬὮὧὬ", option.Id);
        double raw = (double)Call(Gear, "ὥὦὨὦὪὭὡὧὬὦὢ", option, info.Level, rank[0], rank[1], rank[2]);
        return new { option.Id, option.GroupId, stat = ((Define_CharStatOption)option.Id).ToString(), baseValue, value, raw, percent };
    }

    static object Equipment(EquipDBInfo item)
    {
        var info = item.BaseInfo;
        var table = (EquipmentTable)Call(Gear, "ὮὯὣὤὥὧὧὡὩὣὮ", info.Id);
        return new { instance = item.InvenIndex.ToString(), owner = item.UseChar.ToString(), info.Id, name = Label(table.ItemNameTextId), info.Level, table.Grade, table.SlotType, table.QualityType, table.PrivateUniqueCharId, table.AttackType, table.IsMonsterHunt, table.GrowthGroupId, table.RankGroupId, table.OptionRerollId, subOptionGroupIds = table.SubOptionGroupId.ToArray(), rank = info.Rank.ToArray(), item.LockFlag,
            main = info.MainOption.Select(option => Option(item, option)).ToArray(),
            sub = info.SubOption.Select(option => Option(item, option)).ToArray(),
            exclusive = Option(item, info.ResolvedPrivateOption) };
    }

    // 道具名。不能直接调游戏的 ὪὩὦὬὦὭὯὫὥὦὭ.ὨὠὥὠὭὮὤὤὠὡὪ：它对不认识的类型（鱼 56、生活道具 66 等）会让游戏
    // 弹「Data not found exception (ItemBaseDTO …)」错误窗（助手 0.5.0 一键日常实机踩到）。
    // 这里先走不弹窗的 ὫὨὩὦὣὤὥὫὨὨὭ(类型, 编号, out 数据)，不认识的再按游戏奖励图标函数 ὮὦὣὣὭὤὬὢὪὯὫ 的做法逐类查表（都先判空，不弹窗）。
    internal static string ItemName(int type, int id)
    {
        try { return ItemNameSafe(type, id) ?? ""; }
        catch (Exception) { return ""; }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static string ItemNameSafe(int type, int id)
    {
        ὣὣὠὦὢὥὤὯὫὨὯ data;
        if (ὪὩὦὬὦὭὯὫὥὦὭ.ὫὨὩὦὣὤὥὫὨὨὭ((ὬὢὩὮὠὫὨὨὦὦὥ)type, id, out data) && data != null)
            return ὢὦὢὥὣὭὤὩὯὬὨ.ὣὪὡὢὥὭὨὥὪὭὩ(data.ὬὡὦὭὠὭὭὯὠὥὨ);
        switch (type)
        {
            case 56:
            {
                FishingFishTable fish = ὥὨὤὬὠὨὤὦὯὧὥ.ὮὢὤὠὫὦὩὡὪὯὮ(id);
                return fish != null ? ὢὦὢὥὣὭὤὩὯὬὨ.ὣὪὡὢὥὭὨὥὪὭὩ(fish.NameTextId) : "";
            }
            case 66:
            {
                LifeItemTable life = ὥὬὪὣὦὮὨὣὥὦὫ.ὢὨὥὤὣὬὪὯὫὬὣ(id);
                return life != null ? ὢὦὢὥὣὭὤὩὯὬὨ.ὣὪὡὢὥὭὨὥὪὭὩ(life.NameTextId) : "";
            }
            case 9:   // 随机箱：背包取名走 RandomBoxTable.ItemNameRandomBoxTextId → RandomBoxTextTable；游戏自己的取表函数查不到会弹窗，先直接查原始表确认两行都在
            {
                var raw = gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
                if (raw == null) return "";
                RandomBoxTable box = raw.GetValueObject<RandomBoxTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_COMMON, "RandomBoxTable", id);
                if (box == null || box.ItemNameRandomBoxTextId == 0) return "";
                RandomBoxTextTable text = raw.GetValueObject<RandomBoxTextTable>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_COMMON, "RandomBoxTextTable", "id", box.ItemNameRandomBoxTextId);
                return text != null ? ὢὦὢὥὣὭὤὩὯὬὨ.ὪὣὤὮὣὮὣὥὪὡὣ(box.ItemNameRandomBoxTextId) : "";
            }
            case 25: case 65: case 67: case 74:   // 游戏函数里这几类查不到只留空、不弹窗
            {
                ὩὯὩὭὨὨὬὨὯὥὣ icon;
                string name, sprite;
                ὪὩὦὬὦὭὯὫὥὦὭ.ὮὦὣὣὭὤὬὢὪὯὫ(type, id, out icon, out name, out sprite);
                return name ?? "";
            }
        }
        return "";
    }

    // 1.3.5：火把是天空之路（哥布林遗迹 / 史莱姆王国 / 圣石洞穴）用的，不是救赎之塔；PvpTicket 是镜中之战（PVP）票。
    // 救赎之塔门票、黄金竞技场票、约会行动力不在 UserDBInfo 上，按游戏自己的货币查询函数取（ExtraBalances）。
    static Dictionary<string, long> Balances(UserDBInfo user)
    {
        var balances = new Dictionary<string, long> {
            {"金币", user.Gold}, {"免费钻石", user.FreeJewelry}, {"付费钻石", user.Jewelry}, {"希望粉末", user.HopePowder},
            {"天赋神药", user.Catalyst}, {"免费米饭", user.FreeHuntingAp}, {"额外米饭", user.BonusHuntingAp}, {"勋章", user.Medal},
            {"恶魔城货币", user.EvilCastleCoin}, {"公会币", user.GuildCoin}, {"装备里程", user.EquipMileage}, {"抽卡里程", user.Mileage},
            {"镜中之战免费票", user.PvpTicket}, {"镜中之战储备票", user.PvpTicketStack}, {"餐厅币", user.CafeteriaCoin},
            {"钓鱼币", user.FishingCoin}, {"黄金竞技场币", user.ColosseumCoin}, {"小游戏币", user.MiniGameCoin},
            {"活动免费行动力", user.EventApFree}, {"活动储备行动力", user.EventApStack}, {"天空之路免费火把", user.FreeTorchLightAp},
            {"天空之路储备火把", user.TorchLightAp}, {"亲密度免费行动力", user.FriendshipApFree}, {"亲密度储备行动力", user.FriendshipApStack}
        };
        try { ExtraBalances(balances); } catch { }
        return balances;
    }

    // 游戏货币查询函数 ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(货币类型, false)（与一键日常「今天还剩」读免费票同一个），
    // 类型编号见客户端枚举 ὬὢὩὮὠὫὨὨὦὦὥ：救赎之塔门票 35 / 38，约会行动力 41 / 42，黄金竞技场票 52 / 53
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ExtraBalances(Dictionary<string, long> balances)
    {
        var map = new[] {
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("救赎之塔免费门票", ὬὢὩὮὠὫὨὨὦὦὥ.RoguelikeTicketFree),
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("救赎之塔付费门票", ὬὢὩὮὠὫὨὨὦὦὥ.RoguelikeTicketPaid),
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("黄金竞技场免费票", ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketFree),
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("黄金竞技场付费票", ὬὢὩὮὠὫὨὨὦὦὥ.ColosseumTicketPaid),
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("约会免费行动力", ὬὢὩὮὠὫὨὨὦὦὥ.FreeDatingAP),
            new KeyValuePair<string, ὬὢὩὮὠὫὨὨὦὦὥ>("约会储备行动力", ὬὢὩὮὠὫὨὨὦὦὥ.StackDatingAP),
        };
        foreach (var pair in map)
        {
            try { balances[pair.Key] = ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(pair.Value, false); }
            catch { }
        }
    }

    static object Resources(UserDBInfo user, List<ItemDBInfo> items, Dictionary<string, long> balances)
    {
        var stacks = items.OrderBy(item => item.Type).ThenBy(item => item.Id).ThenBy(item => item.InvenIndex).Select(item => new {
            instance = item.InvenIndex.ToString(), item.Type, item.Id, item.Count, name = ItemName(item.Type, item.Id), item.KeepFlag, item.ExpiryTime
        }).ToArray();
        return new { balances, stackCount = stacks.Length, stacks, capacity = new { user.InvenSlot, user.StorageSlot, user.EquipSlot, user.EquipStorageSlot } };
    }

    static object[] ItemCosts(IList<int> types, IList<int> ids, IList<int> counts)
    {
        if (types == null || ids == null || counts == null) return new object[0];
        int n = Math.Min(types.Count, Math.Min(ids.Count, counts.Count));
        var list = new List<object>(n);
        for (int i = 0; i < n; i++)
        {
            if (counts[i] <= 0) continue;
            list.Add(new { Type = types[i], Id = ids[i], Count = counts[i], name = ItemName(types[i], ids[i]) });
        }
        return list.ToArray();
    }

    // 反编译确认：RawDataManager.GetTableList<T>(string) 与 GetTableByQuery<T>(string) 都把参数当完整 SQL 执行，
    // 出错时游戏弹「Data not found exception … near "XxxTable": syntax error」。之前误把表名传给 GetTableList 导致弹窗。
    // 这里只用 GetTableByQuery 执行完整合法的 "SELECT * FROM 表名"（双键表 growth / ranks / option 只能这样读），读不到再退到 GetTableDictionary。
    static List<T> ReadTable<T>(object manager, MethodInfo queryGetter, MethodInfo dictGetter, string name)
    {
        if (queryGetter != null)
        {
            try
            {
                var rows = (List<T>)queryGetter.MakeGenericMethod(typeof(T)).Invoke(manager, new object[] { "SELECT * FROM " + name });
                if (rows != null && rows.Count > 0) return rows;
            }
            catch { }
        }
        try
        {
            var dict = (Dictionary<string, T>)dictGetter.MakeGenericMethod(typeof(T)).Invoke(manager,
                new object[] { Enum.ToObject(dictGetter.GetParameters()[0].ParameterType, 0), name });
            return dict == null ? new List<T>() : dict.Values.ToList();
        }
        catch { return new List<T>(); }
    }

    static object Economy()
    {
        var managerType = Client.GetType("RawDataManager", true);
        var queryGetter = managerType.GetMethods().FirstOrDefault(method => method.Name == "GetTableByQuery" && method.IsGenericMethodDefinition && method.GetParameters().Length == 1);
        var dictGetter = managerType.GetMethods().Single(method => method.Name == "GetTableDictionary" && method.IsGenericMethodDefinition && method.GetParameters().Length == 2);
        var instanceGetter = managerType.BaseType.GetMethod("get_Instance", Static | BindingFlags.DeclaredOnly);
        if (instanceGetter == null) return null;
        var manager = instanceGetter.Invoke(null, null);

        var growth = ReadTable<EquipmentGrowthTable>(manager, queryGetter, dictGetter, "EquipmentGrowthTable")
            .OrderBy(row => row.GroupId).ThenBy(row => row.Id)
            .Select(row => (object)new {
                row.GroupId, row.Id, ratio = row.UpgradeSuccessRatio, point = row.GrowthPoint,
                costs = ItemCosts(row.UpgradeItemType, row.UpgradeItemId, row.UpgradeItemCount),
                dismantle = ItemCosts(row.BreakResultItemType, row.BreakResultItemId, row.BreakResultItemCount)
            }).ToArray();

        var grades = ReadTable<EquipmentGradeTable>(manager, queryGetter, dictGetter, "EquipmentGradeTable")
            .OrderBy(row => row.Id)
            .Select(row => (object)new {
                row.Id, smeltCosts = ItemCosts(row.RankSmeltItemType, row.RankSmeltItemId, row.RankSmeltItemCount)
            }).ToArray();

        var ranks = ReadTable<EquipmentRankTable>(manager, queryGetter, dictGetter, "EquipmentRankTable")
            .OrderBy(row => row.GroupId).ThenBy(row => row.Id)
            .Select(row => (object)new {
                row.GroupId, row.Id, ratios = row.RankRatio.ToArray(), values = row.RankValue.ToArray(), points = row.GrowthPoint.ToArray()
            }).ToArray();

        var reroll = ReadTable<EquipmentOptionRerollTable>(manager, queryGetter, dictGetter, "EquipmentOptionRerollTable")
            .OrderBy(row => row.Id)
            .Select(row => (object)new {
                row.Id,
                costs = ItemCosts(row.RerollItemType, row.RerollItemId, row.RerollItemCount),
                lockCounts = row.LockItemCount.ToArray()
            }).ToArray();

        object rerollDefault = null;
        try
        {
            var rdMethod = managerType.GetMethod("GetEquipmentRerollDefaultTable", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var rd = rdMethod == null ? null : (EquipmentRerollDefaultTable)rdMethod.Invoke(manager, null);
            if (rd != null)
            {
                rerollDefault = new {
                    rd.Id, rd.ChangeRatio, rd.MaterialItemType, rd.MaterialItemId, materialName = ItemName(rd.MaterialItemType, rd.MaterialItemId),
                    rd.ResultItemType, rd.ResultItemId, resultName = ItemName(rd.ResultItemType, rd.ResultItemId)
                };
            }
        }
        catch { }

        var optionPools = ReadTable<EquipmentOptionTable>(manager, queryGetter, dictGetter, "EquipmentOptionTable")
            .GroupBy(row => row.GroupId).OrderBy(group => group.Key)
            .ToDictionary(group => group.Key.ToString(), group => group.OrderBy(row => row.Id).Select(row => (object)new {
                row.Id, stat = ((Define_CharStatOption)row.Id).ToString(), weight = row.GetRatio
            }).ToArray());

        var mileage = ReadTable<EquipmentMileageTable>(manager, queryGetter, dictGetter, "EquipmentMileageTable")
            .OrderBy(row => row.Id)
            .Select(row => (object)new {
                row.Id,
                use = new { Type = row.UseItemType, Id = row.UseItemId, Count = row.UseItemCount, name = ItemName(row.UseItemType, row.UseItemId) },
                reward = new { Type = row.MileageItemType, Id = row.MileageItemId, Count = row.MileageItemCount, name = ItemName(row.MileageItemType, row.MileageItemId) }
            }).ToArray();

        return new { growth, grades, ranks, reroll, rerollDefault, optionPools, mileage };
    }

    static object[] Catalog()
    {
        var args = new object[] { null };
        Call("ὡὯὧὢὬὭὣὤὯὮὦ", "ὡὤὬὧὬὦὮὩὯὫὣ", args);
        var recipes = new Dictionary<int, EquipmentMakingTable>();
        var craftOdds = new Dictionary<int, object>();
        foreach (var recipe in ((List<EquipmentMakingTable>)args[0]).OrderBy(row => row.Id))
        {
            var box = Call("ὬὢὧὯὤὮὬὬὭὯὬ", "ὫὨὮὡὨὤὯὮὦὮὤ", recipe.ResultItemId);
            if (box == null) continue;
            var groupId = box.GetType().GetField("ὣὣὨὦὭὠὦὪὪὭὣ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(box);
            var rewards = (RewardGroupTable)Call("ὬὢὧὯὤὮὬὬὭὯὬ", "ὯὪὪὢὤὦὨὮὩὩὥ", groupId);
            if (rewards == null) continue;
            long totalWeight = 0;
            for (int i = 0; i < rewards.Ratio.Count; i++) totalWeight += rewards.Ratio[i];
            for (int index = 0; index < rewards.ItemId.Count; index++)
            {
                if (index < rewards.ItemType.Count && rewards.ItemType[index] == 10 && !recipes.ContainsKey(rewards.ItemId[index]))
                {
                    recipes.Add(rewards.ItemId[index], recipe);
                    int w = index < rewards.Ratio.Count ? rewards.Ratio[index] : 0;
                    craftOdds[rewards.ItemId[index]] = new { weight = w, totalWeight, prob = totalWeight > 0 ? (double)w / totalWeight : 0d };
                }
            }
        }
        var managerType = Client.GetType("RawDataManager", true);
        var getter = managerType.GetMethods().Single(method => method.Name == "GetTableDictionary" && method.IsGenericMethodDefinition && method.GetParameters().Length == 2);
        var instanceGetter = managerType.BaseType.GetMethod("get_Instance", Static | BindingFlags.DeclaredOnly);
        if (instanceGetter == null) throw new InvalidDataException("客户端图鉴入口不可用");
        var manager = instanceGetter.Invoke(null, null);
        var entries = ((Dictionary<string, EquipmentTable>)getter.MakeGenericMethod(typeof(EquipmentTable)).Invoke(manager,
            new object[] { Enum.ToObject(getter.GetParameters()[0].ParameterType, 0), "EquipmentTable" })).Values;
        return entries.Where(table => table.PrivateUniqueCharId == 0 && table.Grade == 4 && table.QualityType == 3 && table.IsMonsterHunt == 0 && table.SlotType < 5)
            .OrderBy(table => table.Id).Select(table => {
                var main = table.MainOptionGroupId.Select(group => Values(group, table.MaxLevel, 3, 4, 4)).ToArray();
                var subSlots = table.SubOptionGroupId.Select(group => Values(group, table.MaxLevel, 3, 4, 4)).ToArray();
                EquipmentMakingTable recipe;
                recipes.TryGetValue(table.Id, out recipe);
                object odds;
                craftOdds.TryGetValue(table.Id, out odds);
                var costs = recipe == null ? null : recipe.MaterialItemId.Select((id, index) => new {
                    Id = id, Type = recipe.MaterialItemType[index], Count = recipe.MaterialItemCount[index], name = ItemName(recipe.MaterialItemType[index], id)
                }).ToArray();
                return (object)new { table.Id, table.UniqueEquipId, name = Label(table.ItemNameTextId), table.SlotType, table.AttackType, table.Grade, table.QualityType, table.MaxLevel, table.GrowthGroupId, table.RankGroupId, table.OptionRerollId, subOptionGroupIds = table.SubOptionGroupId.ToArray(), main, sub = subSlots.SelectMany(group => group).ToArray(), subSlots, costs, craftOdds = odds, recipeId = recipe == null ? 0 : recipe.Id };
            }).ToArray();
    }

    // ---------- 珍藏集（1.3.3 起） ----------
    // 反编译确认（客户端 ef23d8ce）：
    //   已收录记录 = ὮὬὨὮὤὣὠὩὭὢὨ.ὣὮὥὢὧὪὪὭὩὩὫ：Dictionary<分类枚举, Dictionary<图鉴表 Id, PictorialBookDBInfo>>，登录时 IntroUI 发 PictorialBookInfoRequest 拉齐，之后只增不减；
    //   分类枚举名 Character / Talent / Equipment / Cooking / Item / Alchemy / Costume；
    //   游戏里的百分比 = 已收录条数 / 图鉴表总行数（装备 / 天赋按 CensorshipManager 隐藏行剔除，食谱 / 收集品 / 炼金不剔除）；
    //   珍藏集增益当前值 ὮὬὨὮὤὣὠὩὭὢὨ.ὦὮὯὫὥὦὫὡὩὪὡ(stat)，上限 ὤὮὪὯὠὦὤὮὤὫὧ.ὡὩὠὢὬὭὣὩὪὭὬ(stat)，显示哪几项由 ὯὣὢὣὨὩὪὭὭὥὪ.ὣὡὨὥὨὡὨὦὨὣὢ(false, 珍藏集) 决定。
    // 只导出没收录的条目（名称、品阶、获取途径），已收录的只给计数；任何一步失败都只记进 errors，不影响整份快照。
    const string BookType = "ὮὬὨὮὤὣὠὩὭὢὨ";
    const string BookOwned = "ὣὮὥὢὧὪὪὭὩὩὫ";

    static string SafeLabel(int id)
    {
        if (id <= 0) return "";
        try { return (string)Call("ὢὦὢὥὣὭὤὩὯὬὨ", "ὣὪὡὢὥὭὨὥὪὭὩ", id) ?? ""; }
        catch { return ""; }
    }

    // 获取途径的文字：和游戏「获取途径」弹窗（SourcePopupLoopScrollItem）一样查界面文字表。
    // 以前查的是名字表，编号撞上别的名字，餐厅送的食谱显示成「亲卫队队长」（12-22）
    internal static string AcquireLabel(int id)
    {
        if (id <= 0) return "";
        string text = "";
        try { text = ὢὦὢὥὣὭὤὩὯὬὨ.ὤὢὮὨὠὧὦὣὡὠὬ(id); } catch { }
        return String.IsNullOrWhiteSpace(text) ? SafeLabel(id) : text;
    }

    static Dictionary<int, T> TableById<T>(object manager, MethodInfo getter, string name, Func<T, int> key)
    {
        var result = new Dictionary<int, T>();
        var dict = (Dictionary<string, T>)getter.MakeGenericMethod(typeof(T)).Invoke(manager,
            new object[] { Enum.ToObject(getter.GetParameters()[0].ParameterType, 0), name });
        if (dict == null) return result;
        foreach (var row in dict.Values) if (row != null && !result.ContainsKey(key(row))) result.Add(key(row), row);
        return result;
    }

    internal static Dictionary<string, HashSet<int>> CollectionOwned()
    {
        var outer = (System.Collections.IDictionary)Client.GetType(BookType, true).GetField(BookOwned, Static).GetValue(null);
        var owned = new Dictionary<string, HashSet<int>>();
        if (outer == null) return owned;
        foreach (System.Collections.DictionaryEntry entry in outer)
        {
            var inner = entry.Value as Dictionary<int, PictorialBookDBInfo>;
            owned[entry.Key.ToString()] = inner == null ? new HashSet<int>() : new HashSet<int>(inner.Keys);
        }
        return owned;
    }

    static int CollectionOwnedCount()
    {
        try { return CollectionOwned().Values.Sum(set => set.Count); }
        catch { return -1; }
    }

    static object Collection()
    {
        var errors = new List<string>();
        Dictionary<string, HashSet<int>> owned;
        try { owned = CollectionOwned(); }
        catch (Exception error) { return new { loaded = false, errors = new[] { "已收录记录读取失败：" + error.Message } }; }
        if (owned.Count == 0) return new { loaded = false, errors = new[] { "客户端还没拉取珍藏集记录" } };
        Func<string, int, bool> has = (kind, id) => { HashSet<int> set; return owned.TryGetValue(kind, out set) && set.Contains(id); };
        Func<string, int> ownedCount = kind => { HashSet<int> set; return owned.TryGetValue(kind, out set) ? set.Count : 0; };

        var managerType = Client.GetType("RawDataManager", true);
        var getter = managerType.GetMethods().Single(method => method.Name == "GetTableDictionary" && method.IsGenericMethodDefinition && method.GetParameters().Length == 2);
        var manager = managerType.BaseType.GetMethod("get_Instance", Static | BindingFlags.DeclaredOnly).Invoke(null, null);

        // 游戏统计总数时剔除的隐藏行（未上线内容）；读不到就不剔除
        Func<Define_DelayedVisibilityType, int, bool> hidden = (type, id) => false;
        try
        {
            var censorType = Client.GetType("CensorshipManager", true);
            var instanceField = censorType.BaseType.GetField("m_Instance", Static);
            var censor = instanceField == null ? null : instanceField.GetValue(null);
            var check = censorType.GetMethod("IsCensorship", new[] { typeof(Define_DelayedVisibilityType), typeof(int) });
            if (censor != null && check != null) hidden = (type, id) => { try { return (bool)check.Invoke(censor, new object[] { type, id }); } catch { return false; } };
            else errors.Add("隐藏行过滤不可用，总数可能偏大");
        }
        catch (Exception error) { errors.Add("隐藏行过滤不可用：" + error.Message); }

        var acquire = new Dictionary<int, ItemAcquireTable>();
        try { acquire = TableById<ItemAcquireTable>(manager, getter, "ItemAcquireTable", row => row.Id); }
        catch (Exception error) { errors.Add("获取途径表读取失败：" + error.Message); }
        Func<IEnumerable<int>, object[]> sources = ids => ids == null ? new object[0] : ids.Where(id => id > 0).Distinct().Select(id => {
            ItemAcquireTable row;
            acquire.TryGetValue(id, out row);
            return (object)new { id, title = row == null ? "" : AcquireLabel(row.AcquireTitleTextId), desc = row == null ? "" : AcquireLabel(row.AcquireDescTextId) };
        }).ToArray();

        var categories = new List<object>();
        try
        {
            var tables = TableById<EquipmentTable>(manager, getter, "EquipmentTable", row => row.Id);
            var book = TableById<EquipmentPictorialBookTable>(manager, getter, "EquipmentPictorialBookTable", row => row.Id).Values
                .Where(row => !hidden(Define_DelayedVisibilityType.EquipmentPictorialBookTable, row.Id)).OrderBy(row => row.Id).ToList();
            var missing = book.Where(row => !has("Equipment", row.Id)).Select(row => {
                EquipmentTable t;
                tables.TryGetValue(row.EquipmentId, out t);
                return (object)new { row.Id, refId = row.EquipmentId, row.Category, groupId = row.EquipmentGroupId,
                    name = t != null ? SafeLabel(t.ItemNameTextId) : ItemName(10, row.EquipmentId),
                    grade = t == null ? 0 : t.Grade, slot = t == null ? -1 : t.SlotType, quality = t == null ? 0 : t.QualityType,
                    exclusive = t == null ? 0 : t.PrivateUniqueCharId, hunt = t == null ? 0 : t.IsMonsterHunt,
                    sources = sources(t == null ? null : t.ItemAcquireId) };
            }).ToArray();
            categories.Add(new { key = "equipment", total = book.Count, owned = book.Count(row => has("Equipment", row.Id)), ownedRaw = ownedCount("Equipment"),
                tabs = new[] { SafeLabel(1271), SafeLabel(1272) }, missing });
        }
        catch (Exception error) { errors.Add("装备图鉴读取失败：" + error.Message); }

        try
        {
            var tables = TableById<CookingTable>(manager, getter, "CookingTable", row => row.Id);
            var book = TableById<CookingPictorialBookTable>(manager, getter, "CookingPictorialBookTable", row => row.Id).Values.OrderBy(row => row.Id).ToList();
            var missing = book.Where(row => !has("Cooking", row.Id)).Select(row => {
                CookingTable t;
                tables.TryGetValue(row.CookingId, out t);
                return (object)new { row.Id, refId = row.CookingId,
                    name = t != null ? SafeLabel(t.RecipeNameTextId) : ItemName(7, row.CookingId),
                    grade = t == null ? 0 : t.Grade, talentLevel = t == null ? 0 : t.TalentLevel,
                    sources = sources(t == null ? null : t.ItemAcquireId) };
            }).ToArray();
            categories.Add(new { key = "cooking", total = book.Count, owned = book.Count(row => has("Cooking", row.Id)), ownedRaw = ownedCount("Cooking"), missing });
        }
        catch (Exception error) { errors.Add("食谱图鉴读取失败：" + error.Message); }

        try
        {
            var tables = TableById<CollectionTable>(manager, getter, "CollectionTable", row => row.Id);
            var book = TableById<ItemPictorialBookTable>(manager, getter, "ItemPictorialBookTable", row => row.Id).Values.OrderBy(row => row.Id).ToList();
            var missing = book.Where(row => !has("Item", row.Id)).Select(row => {
                CollectionTable t = null;
                if (row.Category == 0) tables.TryGetValue(row.ItemId, out t);
                return (object)new { row.Id, refId = row.ItemId, row.Category, packId = row.PackId,
                    name = t != null ? SafeLabel(t.ItemNameTextId) : ItemName(row.Category == 0 ? 17 : 13, row.ItemId),
                    grade = t == null ? 0 : t.Grade, type = t == null ? 0 : t.Type,
                    acquireText = t == null ? "" : SafeLabel(t.ItemAcquireNameTextId),
                    sources = sources(t == null ? null : t.ItemAcquireId) };
            }).ToArray();
            categories.Add(new { key = "item", total = book.Count, owned = book.Count(row => has("Item", row.Id)), ownedRaw = ownedCount("Item"), missing });
        }
        catch (Exception error) { errors.Add("收集品图鉴读取失败：" + error.Message); }

        try
        {
            var book = TableById<AlchemyPictorialBookTable>(manager, getter, "AlchemyPictorialBookTable", row => row.Id).Values.OrderBy(row => row.Id).ToList();
            var missing = book.Where(row => !has("Alchemy", row.Id)).Select(row => (object)new { row.Id, refId = row.ItemId, row.Category, name = ItemName(8, row.ItemId) }).ToArray();
            categories.Add(new { key = "alchemy", total = book.Count, owned = book.Count(row => has("Alchemy", row.Id)), ownedRaw = ownedCount("Alchemy"), missing });
        }
        catch (Exception error) { errors.Add("炼金图鉴读取失败：" + error.Message); }

        try
        {
            var book = TableById<TalentPictorialBookTable>(manager, getter, "TalentPictorialBookTable", row => row.Id).Values
                .Where(row => !hidden(Define_DelayedVisibilityType.TalentPictorialBookTable, row.Id)).OrderBy(row => row.Id).ToList();
            var missing = book.Where(row => !has("Talent", row.Id)).Select(row => (object)new { row.Id, name = SafeLabel(row.TalentPictorialDescLocalTextId) }).ToArray();
            categories.Add(new { key = "talent", total = book.Count, owned = book.Count(row => has("Talent", row.Id)), ownedRaw = ownedCount("Talent"), missing });
        }
        catch (Exception error) { errors.Add("天赋图鉴读取失败：" + error.Message); }

        object[] buffs = new object[0];
        try
        {
            var stats = (List<Define_CharStatOption>)Call("ὯὣὢὣὨὩὪὭὭὥὪ", "ὣὡὨὥὨὡὨὦὨὣὢ", false, Define_BuffCategory.BuffCategoryCollection);
            buffs = stats.Select(stat => (object)new { stat = stat.ToString(), current = (double)Call(BookType, "ὦὮὯὫὥὦὫὡὩὪὡ", stat), max = (double)Call(Stats, "ὡὩὠὢὬὭὣὩὪὭὬ", stat) }).ToArray();
        }
        catch (Exception error) { errors.Add("珍藏集增益读取失败：" + error.Message); }

        return new { loaded = true, ownedByKind = owned.ToDictionary(pair => pair.Key, pair => pair.Value.Count), buffs, categories, errors };
    }

    static object CollectionSafe()
    {
        try { return Collection(); }
        catch (Exception error) { return new { loaded = false, errors = new[] { "珍藏集采集失败：" + error.Message } }; }
    }

    // ---------- 锻造配方与炼金（1.3.4 起） ----------
    // 装备制作 = EquipmentMakingTable（材料、需要的锻造天赋等级）；ResultItemId 是一个「盒子」道具，盒子的 RewardGroupTable 按权重出一件装备（同一件装备的不同品质）。
    // 读取路径与 Catalog() 相同（反编译确认，客户端 ef23d8ce）。Catalog() 只导出 UR 传说那 30 条，这里导出全部配方和每个配方能出的全部装备与概率，
    // 规划器据此算「补齐珍藏集缺口每件装备要搓几次」；炼金表用来判断缺的精炼材料能不能从原料炼出来。任何一步失败都只记进 errors。
    static object Crafting()
    {
        var errors = new List<string>();
        var managerType = Client.GetType("RawDataManager", true);
        var queryGetter = managerType.GetMethods().FirstOrDefault(method => method.Name == "GetTableByQuery" && method.IsGenericMethodDefinition && method.GetParameters().Length == 1);
        var dictGetter = managerType.GetMethods().Single(method => method.Name == "GetTableDictionary" && method.IsGenericMethodDefinition && method.GetParameters().Length == 2);
        var instanceGetter = managerType.BaseType.GetMethod("get_Instance", Static | BindingFlags.DeclaredOnly);
        if (instanceGetter == null) return new { recipes = new object[0], alchemy = new object[0], errors = new[] { "客户端数据表入口不可用" } };
        var manager = instanceGetter.Invoke(null, null);

        var tables = new Dictionary<int, EquipmentTable>();
        try { tables = TableById<EquipmentTable>(manager, dictGetter, "EquipmentTable", row => row.Id); }
        catch (Exception error) { errors.Add("装备表读取失败：" + error.Message); }

        object[] recipes = new object[0];
        try
        {
            // 优先整表读取（含当前锻造天赋还做不了的配方）；读不到再用 Catalog() 那条锻造界面列表
            var list = ReadTable<EquipmentMakingTable>(manager, queryGetter, dictGetter, "EquipmentMakingTable");
            if (list.Count == 0)
            {
                var args = new object[] { null };
                Call("ὡὯὧὢὬὭὣὤὯὮὦ", "ὡὤὬὧὬὦὮὩὯὫὣ", args);
                list = (List<EquipmentMakingTable>)args[0] ?? new List<EquipmentMakingTable>();
                errors.Add("配方整表读不到，改用锻造界面列表");
            }
            recipes = list.OrderBy(row => row.Id).Select(recipe => {
                var rewards = new List<object>();
                int dropType = 0, dropCount = 0;
                string problem = null;
                try
                {
                    var box = Call("ὬὢὧὯὤὮὬὬὭὯὬ", "ὫὨὮὡὨὤὯὮὦὮὤ", recipe.ResultItemId);
                    if (box == null) problem = "没有对应的盒子道具";
                    else
                    {
                        var groupId = box.GetType().GetField("ὣὣὨὦὭὠὦὪὪὭὣ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(box);
                        var group = (RewardGroupTable)Call("ὬὢὧὯὤὮὬὬὭὯὬ", "ὯὪὪὢὤὦὨὮὩὩὥ", groupId);
                        if (group == null) problem = "没有对应的奖励组";
                        else
                        {
                            dropType = group.DropType; dropCount = group.DropCount;
                            long total = 0;
                            for (int i = 0; i < group.Ratio.Count; i++) total += group.Ratio[i];
                            int n = Math.Min(group.ItemId.Count, group.ItemType.Count);
                            for (int i = 0; i < n; i++)
                            {
                                int weight = i < group.Ratio.Count ? group.Ratio[i] : 0;
                                int count = i < group.ItemCount.Count ? group.ItemCount[i] : 1;
                                EquipmentTable t = null;
                                if (group.ItemType[i] == 10) tables.TryGetValue(group.ItemId[i], out t);
                                rewards.Add(new { Type = group.ItemType[i], Id = group.ItemId[i], Count = count, weight, prob = total > 0 ? (double)weight / total : 0d,
                                    name = t != null ? SafeLabel(t.ItemNameTextId) : ItemName(group.ItemType[i], group.ItemId[i]),
                                    grade = t == null ? 0 : t.Grade, quality = t == null ? -1 : t.QualityType, slot = t == null ? -1 : t.SlotType,
                                    exclusive = t == null ? 0 : t.PrivateUniqueCharId, unique = t == null ? 0 : t.UniqueEquipId, attack = t == null ? -1 : t.AttackType });
                            }
                        }
                    }
                }
                catch (Exception error) { problem = error.GetBaseException().Message; }
                return (object)new { recipe.Id, name = SafeLabel(recipe.ItemNameLocalTextId), talentLevel = recipe.TalentLevel, sortOrder = recipe.SortOrder,
                    result = new { Type = recipe.ResultItemType, Id = recipe.ResultItemId, Count = recipe.ResultItemCount, name = ItemName(recipe.ResultItemType, recipe.ResultItemId) },
                    costs = ItemCosts(recipe.MaterialItemType, recipe.MaterialItemId, recipe.MaterialItemCount), dropType, dropCount, rewards, problem };
            }).ToArray();
        }
        catch (Exception error) { errors.Add("锻造配方读取失败：" + error.GetBaseException().Message); }

        object[] alchemy = new object[0];
        try
        {
            alchemy = ReadTable<AlchemyTable>(manager, queryGetter, dictGetter, "AlchemyTable").OrderBy(row => row.Id).Select(row => (object)new {
                row.Id, category = row.AlchemyCategory, talentLevel = row.TalentLevel,
                costs = ItemCosts(row.MaterialItemType, row.MaterialItemId, row.MaterialItemCount),
                result = new { Type = row.ResultItemType, Id = row.ResultItemId, Count = row.ResultItemCount, name = ItemName(row.ResultItemType, row.ResultItemId) }
            }).ToArray();
        }
        catch (Exception error) { errors.Add("炼金表读取失败：" + error.GetBaseException().Message); }

        object talent = null;   // 锻造天赋：做得了哪些配方、每次花多少天赋神药（助手 0.1.38 起）
        try { talent = GearAssistant.CraftTalentInfo(); }
        catch (Exception error) { errors.Add("锻造天赋读取失败：" + error.GetBaseException().Message); }

        return new { recipes, alchemy, talent, errors };
    }

    static object CraftingSafe()
    {
        try { return Crafting(); }
        catch (Exception error) { return new { recipes = new object[0], alchemy = new object[0], errors = new[] { "锻造配方采集失败：" + error.Message } }; }
    }

    static object[] Values(int group, int level, int rank1, int rank2, int rank3)
    {
        if (group <= 0) return new object[0];
        var rows = (List<EquipmentOptionTable>)Call(Gear, "ὮὪὤὡὮὨὠὯὩὯὨ", group);
        return rows.Select(row => {
            var option = new EquipOptionInfo { Id = row.Id, GroupId = group };
            double raw = (double)Call(Gear, "ὥὦὨὦὪὭὡὧὬὦὢ", option, level, rank1, rank2, rank3);
            bool percent = (bool)Call(Stats, "ὤὪὬὮὡὭὠὬὮὧὬ", row.Id);
            return (object)new { row.Id, row.GroupId, stat = ((Define_CharStatOption)row.Id).ToString(), weight = row.GetRatio, raw, percent, value = percent ? raw * 100 : raw };
        }).ToArray();
    }

    // 管理对象可能在第 0 帧就被游戏清掉（这个组件随之销毁），所以这里只碰托管字段，不碰 gameObject / enabled 等 Unity 成员
    void Capture()
    {
        if (Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + 3f;
        string request = Path.Combine(folder, "request.snapshot");
        bool requested = File.Exists(request);
        if (requested) GachaAsked = true;
        // 轻量刷新（助手 0.6.12）：终端窗口切到前台时放 request.refresh。只在游戏窗口不在前台时采（卡的那一下落在看终端的时候）；
        // 游戏已经回到前台就丢掉这次请求，不管游戏失焦时会不会暂停，都不会卡在玩的时候。状态没变只算一次哈希，不重采
        string refresh = Path.Combine(folder, "request.refresh");
        bool refreshAsked = false;
        if (File.Exists(refresh))
        {
            if (Application.isFocused) RemoveRequest(refresh);
            else refreshAsked = true;
        }
        // 条目数签名每轮都记（只是几次反射取值，很便宜），请求到时签名多半已稳定，不用再等 3 轮；重算放在下面的请求判断之后
        try
        {
            var user = (UserDBInfo)Prop(Account, "ὪὨὪὩὮὨὧὮὩὦὧ");
            if (user == null || user.OwnerIndex <= 0) return;
            var roster = (Dictionary<long, CharDBInfo>)Client.GetType(Account).GetField("ὢὠὫὠὥὣὩὡὨὮὦ", Static).GetValue(null);
            var gear = (EquipDBInfo[])Prop("ὬὪὤὧὪὩὣὪὨὬὮ", "ὯὩὧὩὢὬὬὣὫὬὤ");
            var outfits = (Dictionary<long, CostumeDBInfo>)Client.GetType("ὦὧὬὥὬὢὯὣὦὭὥ").GetField("ὣὥὬὤὩὤὦὧὮὮὢ", Static).GetValue(null);
            if (roster == null || roster.Count == 0 || gear == null || gear.Length == 0 || outfits == null || outfits.Count == 0) return;
            var items = (List<ItemDBInfo>)Prop(Account, "ὨὢὫὣὭὬὭὭὧὨὪ");
            if (items == null) return;
            string signature = user.OwnerIndex + ":" + roster.Count + ":" + gear.Length + ":" + outfits.Count + ":" + items.Count;
            if (stable != signature) { stable = signature; passes = 0; }
            if (++passes < 3) return;
            TradeData.Poll(folder, items, Logger);   // 跑商数据（0.1.20）：自己限流，只读不发请求
            if (captured && !requested && !RefreshAsked && !refreshAsked) return;
            if (refreshAsked) RemoveRequest(refresh); // 一个请求只采一次：采完、状态没变、采集出错都不再重试
            var balances = Balances(user);
            int currentHash = MixState(user.OwnerIndex.GetHashCode(), new[] { user.InvenSlot, user.StorageSlot, user.EquipSlot, user.EquipStorageSlot });
            currentHash = MixState(currentHash, balances.Values);
            currentHash = MixState(currentHash, roster.Values.OrderBy(entry => entry.InvenIndex));
            currentHash = MixState(currentHash, gear.OrderBy(entry => entry.InvenIndex));
            currentHash = MixState(currentHash, outfits.Values.OrderBy(entry => entry.InvenIndex));
            currentHash = MixState(currentHash, items.OrderBy(entry => entry.InvenIndex));
            currentHash = MixState(currentHash, new[] { CollectionOwnedCount() });
            if (captured && !requested && currentHash == stateHash) { RefreshAsked = false; return; }
            var characters = roster.Values.OrderBy(entry => entry.InvenIndex).ToArray();
            if (characters.Any(entry => entry.InvenIndex <= 0) || gear.Any(entry => entry.InvenIndex <= 0)
                || characters.Select(entry => entry.InvenIndex).Distinct().Count() != characters.Length
                || gear.Select(entry => entry.InvenIndex).Distinct().Count() != gear.Length) throw new InvalidDataException("实例主键无效");
            var now = DateTime.UtcNow;
            var costumes = outfits.Values.OrderBy(entry => entry.InvenIndex).ToArray();
            var byCharacter = costumes.ToLookup(entry => CostumeTableFor(entry.Id).UseUniqueCharId);
            var byWearer = gear.ToLookup(entry => entry.UseChar);
            var battleType = "ὫὠὠὯὥὡὦὤὫὮὠ";
            var limits = new { critCap = (double)Prop(battleType, "ὮὮὤὡὡὩὦὢὬὯὦ") * 100,
                critConversion = (double)Prop(battleType, "ὩὡὠὡὣὡὤὬὦὭὤ"), attackCap = (int)Prop(battleType, "ὬὩὫὦὦὭὫὪὦὧὭ") };
            var snapshot = new { schema = 3, generator = CaptureVersion, client = ClientLock.Mvid, capturedAt = now, mode = "empty-equipment-list", characterCount = characters.Length, gearCount = gear.Length, costumeCount = costumes.Length,
                costumes = costumes.Select(Costume).ToArray(), characters = characters.Select(entry => Character(entry, byCharacter, byWearer)).ToArray(), gear = gear.OrderBy(entry => entry.InvenIndex).Select(Equipment).ToArray(),
                resources = Resources(user, items, balances), catalog = Catalog(), economy = Economy(), limits, collection = CollectionSafe(), crafting = CraftingSafe() };
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "account-" + now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + ".json");
            bool archive = requested || !captured;
            if (archive) PublishFile(path, JsonConvert.SerializeObject(snapshot, Formatting.Indented));
            if (archive) PruneArchives(folder);
            captured = true;
            try
            {
                PublishLatest(Path.GetFileName(path), snapshot);
                stateHash = currentHash;
                RefreshAsked = false;
            }
            catch (Exception error) { Logger.LogWarning("配装页索引更新失败：" + error.Message); }
            if (requested) File.Delete(request);
            if (archive) Logger.LogInfo("快照已保存：" + path);
        }
        catch (Exception error)
        {
            Logger.LogError(error);
            next = Time.realtimeSinceStartup + 30f;
        }
    }
}

// 插件宿主：自建的隐藏常驻对象，承载 F10 助手 / F7 一键日常 / F11 钓鱼 / 版本守卫和快照采集，不依赖 BepInEx 管理对象。
// 2026-12-03 实测：2.40.15 客户端在没装 BDX 时，启动第 0 帧就把 BepInEx 管理对象清掉（BepInEx.cfg 的 HideManagerGameObject = false 时），
// 所有插件（含 F8 MOD 设置、F9 换皮）的每帧逻辑全停、没有报错。隐藏对象（HideAndDontSave）不受影响。
// 宿主同时盯着管理对象：没了就记一条警告并把 HideManagerGameObject 打开（下次启动生效）；
// 另外每 5 秒比较游戏时间和真实时间，流速或帧率明显不对时记一行（排查垂直同步卡不住帧率导致的加速）。
sealed class PluginHost : MonoBehaviour
{
    internal static bool Hosted;
    internal static bool ForceVSyncOff;
    internal static Action Tick;
    internal static string ManagerState = "正常";
    static BepInEx.Logging.ManualLogSource log;
    static GameObject manager;
    bool managerLost;
    float nextCheck;
    string tickError = "";
    float windowReal = -1f;
    float windowGame;
    int windowFrames;
    string lastFlow = "正常";
    float nextFlowLog;
    int flowWindows;
    int vsyncOverrides;
    float windowStall;

    // 返回承载组件的对象：成功是自建对象，失败退回 BepInEx 管理对象
    internal static GameObject Launch(GameObject managerObject, BepInEx.Logging.ManualLogSource logger)
    {
        log = logger;
        manager = managerObject;
        try
        {
            var host = new GameObject("BD2Gear.Host");
            host.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<PluginHost>();
            Hosted = true;
            return host;
        }
        catch (Exception error)
        {
            logger.LogWarning("插件宿主对象创建失败，退回挂在 BepInEx 管理对象上：" + error.Message);
            return managerObject;
        }
    }

    void Update()
    {
        // 先量流速、后采快照：采快照会让这一帧卡几秒，放在前面会把卡顿算进下一个窗口的游戏时间（12-03 误报过「1.5 倍」）
        try { Watch(); } catch { }
        try { HoldVSyncOff(); } catch { }
        if (Tick != null)
        {
            try { Tick(); }
            catch (Exception error)
            {
                string text = error.GetType().Name + " " + error.Message;
                if (text != tickError) { tickError = text; log.LogWarning("快照采集出错（已拦截）：" + error); }
            }
        }
    }

    // 游戏在切场景、开设置等很多地方调 AppManager.SetFrameRate，会把 vSyncCount 设回 1（窗口 + 「垂直同步」档，或任何全屏档）。
    // 每帧看一眼，不是 0 就改回 0；帧率上限 targetFrameRate 仍用游戏设的值（垂直同步档是 60），没设上限时补 60，免得空跑几百帧
    void HoldVSyncOff()
    {
        if (!ForceVSyncOff || QualitySettings.vSyncCount == 0) return;
        int was = QualitySettings.vSyncCount;
        QualitySettings.vSyncCount = 0;
        if (Application.targetFrameRate <= 0) Application.targetFrameRate = 60;
        if (vsyncOverrides++ == 0) log.LogInfo("已关闭垂直同步（游戏设的 vSyncCount " + was + "），帧率上限 " + Application.targetFrameRate + "：防止按显示器刷新率推算时间导致加速；MOD 设置里「ForceVSyncOff」可关");
    }

    void Watch()
    {
        float now = Time.realtimeSinceStartup;
        if (!managerLost && now >= nextCheck)
        {
            nextCheck = now + 1f;
            if (manager == null) // Unity 的 == null：对象被销毁后为真
            {
                managerLost = true;
                bool switched = EnableHideManager();
                ManagerState = "被游戏销毁（第 " + Time.frameCount + " 帧前）：F8 MOD 设置、F9 换皮等其它插件本次失效；"
                    + (switched ? "已自动把 BepInEx.cfg 的 HideManagerGameObject 改为 true，重开游戏生效" : "请把 BepInEx.cfg 的 HideManagerGameObject 改为 true");
                log.LogWarning("BepInEx 管理对象" + ManagerState + "。本插件挂在自己的对象上，F7 / F10 / F11 不受影响");
            }
        }
        if (windowReal < 0f) { windowReal = now; windowGame = Time.unscaledTime; windowFrames = Time.frameCount; windowStall = 0f; return; }
        windowStall = Mathf.Max(windowStall, Time.unscaledDeltaTime);
        if (now - windowReal < 5f) return;
        float flow = (Time.unscaledTime - windowGame) / (now - windowReal);
        float fps = (Time.frameCount - windowFrames) / (now - windowReal);
        bool stalled = windowStall > 0.25f; // 窗口里有单帧超过 0.25 秒（加载、采快照）：比值不可信，不判快慢
        windowReal = now; windowGame = Time.unscaledTime; windowFrames = Time.frameCount; windowStall = 0f;
        if (stalled) { flowWindows++; return; }
        // 只报变快（加载卡顿时游戏时间本来就会比真实时间慢）；实际帧率也要看：游戏里不少动画按帧推进，帧率远高于 60 时肉眼同样是加速
        // 帧率上限按游戏设的 targetFrameRate 算（120 档是正常的）；开着垂直同步时 Unity 不管 targetFrameRate，帧率会冲到显示器刷新率
        bool fpsHigh = fps > Mathf.Max(75f, Application.targetFrameRate * 1.25f);
        string label = flow >= 1.25f ? "时间流速约 " + (Mathf.Round(flow * 2f) / 2f).ToString("0.0", CultureInfo.InvariantCulture) + " 倍" : fpsHigh ? "帧率偏高" : "正常";
        string detail = "（流速 " + flow.ToString("0.00", CultureInfo.InvariantCulture) + "，实际 " + fps.ToString("0", CultureInfo.InvariantCulture) + " 帧/秒，vSyncCount "
            + QualitySettings.vSyncCount + "，targetFrameRate " + Application.targetFrameRate + "，屏幕刷新率 "
            + Screen.currentResolution.refreshRateRatio.value.ToString("0.#", CultureInfo.InvariantCulture) + " Hz，" + (Screen.fullScreen ? "全屏 " + Screen.fullScreenMode : "窗口")
            + "，已改垂直同步 " + vsyncOverrides + " 次）";
        // 开局 30 秒、60 秒各记一次实测，之后只在变化时记
        if (++flowWindows == 6 || flowWindows == 12) log.LogInfo("游戏速度实测：" + label + detail);
        if (label == lastFlow || now < nextFlowLog) return;
        lastFlow = label;
        nextFlowLog = now + 30f;
        if (label == "正常") log.LogInfo("游戏速度恢复正常" + detail);
        else log.LogWarning("游戏速度异常：" + label + detail + (ForceVSyncOff ? "：垂直同步已强制关闭仍异常，需另查原因" : "：多半是游戏开着垂直同步却没卡住帧率（窗口化 + 多块屏刷新率不同、显卡驱动设置覆盖等），打开 MOD 设置里的「ForceVSyncOff」可避免"));
    }

    // BepInEx 5.4 的核心设置在 internal 的 ConfigFile.CoreConfig；经它改值会立即写回 BepInEx.cfg，且不会被它稍后保存时改回去
    static bool EnableHideManager()
    {
        try
        {
            var property = typeof(BepInEx.Configuration.ConfigFile).GetProperty("CoreConfig", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var core = property == null ? null : property.GetValue(null, null) as BepInEx.Configuration.ConfigFile;
            BepInEx.Configuration.ConfigEntry<bool> entry;
            if (core == null || !core.TryGetEntry(new BepInEx.Configuration.ConfigDefinition("Chainloader", "HideManagerGameObject"), out entry)) return false;
            if (!entry.Value) entry.Value = true;
            return true;
        }
        catch (Exception error)
        {
            log.LogWarning("自动打开 HideManagerGameObject 失败：" + error.Message);
            return false;
        }
    }
}

