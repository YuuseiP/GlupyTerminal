using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;

// 跑商数据（助手 0.1.20，跑商 A 阶段）：只读游戏设计表和客户端内存，写 captures/account/trade-data.json，不发任何请求。
// 由 AccountSnapshot.Capture 每轮调用 Poll（3 秒一轮），这里自己限流：种子 / 服务器日期 / 背包里食物和材料 / 收藏变了才重写，最多 10 分钟强制刷新一次。
// 逆向依据（客户端 2.41.13，详见 docs/planner/trade-daily-plan.md §3「A 阶段结论」）：
//   出售价目表 = SellItemTable 中 elementType != 10 且 premiumPriceType = 1 的行（RawDataManager.GetSaleMarketItemList 的 SQL）；
//   倍率 ὠὭὪὣὠὣὭὭὭὨὭ.ὣὥὧὯὧὯὬὮὪὫὮ：PremiumPriceType == 1 且 HighPremiumshopId == 店 且 HighPremiumDay == 服务器 Now().Day → 100 + HighPremiumRate；
//     否则 随机(种子 = (long)买卖类型 + 店编号 + ElementType + ElementId + ShopRandSeed) 落在 [100 - DiscountRate, 100 + PremiumRate]（买 = 1，卖 = 2）；
//   价格 = PriceCount × 倍率 / 100（取整）；ShopRandSeed 是 ὠὭὪὣὠὣὭὭὭὨὭ.ὣὥὩὡὢὣὨὮὦὠὦ，只有开过一次商店（ShopInfoResponse）才不为 0；
//   某店的商品 = ProductTable.GroupId == 店编号；价目表参与比较的店 = ὪὦὡὣὪὡὫὡὬὢὮ.ὠὧὡὥὠὮὬὠὮὯὡ()（按卡带类型过滤）；
//   史莱姆 = SellItemTable.Id 4000～4999，招募契约书 = 5000～5999（ὦὯὭὢὢὡὪὠὯὩὥ）。
static class TradeData
{
    const int Schema = 3;   // 3：加 talents（天赋体检，助手 0.1.23）   // 2：加 absorbRewards（吸收物件）、stealNpcs（能偷的 NPC），助手 0.1.21
    const string FileName = "trade-data.json";
    static string lastKey = "";
    static float nextPoll, lastWrite = -10000f;
    static int checkedSeed = -1;
    static object formulaCheck;

    internal static void Poll(string folder, List<ItemDBInfo> items, BepInEx.Logging.ManualLogSource log)
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextPoll) return;
        nextPoll = now + 5f;
        if (!GameReady()) return;
        if (PackCache.Dir == null) PackCache.Dir = Path.Combine(folder, "pack-cache");
        if (seedFile == null) seedFile = Path.Combine(folder, "shop-seed.json");
        if (boughtFile == null) boughtFile = Path.Combine(folder, "shop-bought.json");
        try
        {
            string key = Key(items);
            if (key == lastKey && now - lastWrite < 600f) return;
            var data = Build(items);
            Directory.CreateDirectory(folder);
            Publish(Path.Combine(folder, FileName), JsonConvert.SerializeObject(data, Formatting.None));
            if (lastKey.Length == 0) log.LogInfo("跑商数据已写出：" + FileName + "（种子 " + (ShopSeed() != 0 ? "已读到 " + ShopSeed() + "，来源：" + SeedSource : "未读到：只有服务器在开商店时给，今天还没开过任何商店") + "）");
            lastKey = key;
            lastWrite = now;
        }
        catch (Exception error)
        {
            nextPoll = now + 60f;
            log.LogWarning("跑商数据写出失败：" + error.GetType().Name + "：" + error.Message);
        }
    }

    static void Publish(string path, string contents)
    {
        string staging = path + ".tmp";
        File.WriteAllText(staging, contents);
        AccountSnapshot.ReplaceFile(staging, path);
    }

    // 随机价种子只由服务器在 ShopInfoResponse 里给（开一次商店）；本地无从推算。插件不发请求，
    // 所以开过商店后按服务器日期存一份（shop-seed.json），同一服务器日内重开游戏直接沿用；换天（北京时间 23:00）作废。
    static string seedFile;
    static int savedSeed;
    static string savedSeedDay = "";
    internal static string SeedSource = "";
    // 客户端内存里的种子换天后不会自己清：记下它是哪天给的，过了 23:00 还没重新开过店就不当今天的用
    static int liveSeed;
    static string liveSeedDay = "";
    // 刚开过一次店（服务器刚给过种子）：哪怕数值没变也算今天的
    internal static void SeedOpened()
    {
        try { liveSeed = ὠὭὪὣὠὣὭὭὭὨὭ.ὣὥὩὡὢὣὨὮὦὠὦ; liveSeedDay = ServerNow().ToString("yyyy-MM-dd"); } catch { }
    }
    internal static int ShopSeed()
    {
        int live = ὠὭὪὣὠὣὭὭὭὨὭ.ὣὥὩὡὢὣὨὮὦὠὦ;
        string day = ServerNow().ToString("yyyy-MM-dd");
        if (live != liveSeed) { liveSeed = live; liveSeedDay = day; }
        if (live != 0 && liveSeedDay == day)
        {
            SeedSource = "商店";
            if (live != savedSeed || day != savedSeedDay)
            {
                savedSeed = live; savedSeedDay = day;
                try { if (seedFile != null) Publish(seedFile, JsonConvert.SerializeObject(new { day, seed = live })); } catch { }
            }
            return live;
        }
        if (savedSeedDay.Length == 0 && seedFile != null)
        {
            savedSeedDay = "-";
            try
            {
                if (File.Exists(seedFile))
                {
                    var j = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(seedFile));
                    savedSeed = (int?)j["seed"] ?? 0; savedSeedDay = (string)j["day"] ?? "-";
                }
            }
            catch { }
        }
        if (savedSeed != 0 && savedSeedDay == day) { SeedSource = "今天开商店时存下的"; return savedSeed; }
        SeedSource = "";
        return 0;
    }
    static DateTime ServerNow() { return ὥὠὧὣὧὬὮὢὨὢὭ.ὡὡὫὣὢὯὣὬὭὭὤ.Now(); }

    static string Key(List<ItemDBInfo> items)
    {
        int hash = 17;
        unchecked
        {
            if (items != null)
                foreach (var item in items)
                    if (item != null && (item.Type == 5 || item.Type == 8)) hash = hash * 31 + item.Id * 131 + item.Type * 7 + item.Count;
            var favorites = ὠὭὪὣὠὣὭὭὭὨὭ.ὯὯὮὭὪὠὩὠὪὣὨ();
            if (favorites != null) foreach (var pair in favorites) hash = hash * 31 + pair.Key * 17 + (pair.Value == null ? 0 : pair.Value.Count);
        }
        return ShopSeed() + "|" + ServerNow().ToString("yyyy-MM-dd") + "|" + hash + "|" + TradeTalent.Signature() + "|" + PackCache.Changes + "|" + BoughtSign();
    }

    // 各店今天已买几个：游戏里要先收到过商店信息才有（重开游戏后没开商店前是空的），所以读到过的按服务器日期记进 shop-bought.json，没读到时用记的
    static int[] boughtShops = new int[0];
    static JObject boughtLog;
    static string boughtFile;

    static string BoughtSign()
    {
        int cached = 0; long sum = 0;
        foreach (int shop in boughtShops)
        {
            try
            {
                var info = ὠὭὪὣὠὣὭὭὭὨὭ.ὤὮὡὠὣὪὫὡὪὪὦ(shop);
                if (info == null) continue;
                cached++;
                foreach (var p in info.ProductInfo) if (p != null) sum += p.BuyCount * (long)(p.Id % 97 + 1);
            }
            catch { }
        }
        return cached + ":" + sum;
    }

    // 换了账号（角色编号对不上）或换了天就作废
    static JObject BoughtToday()
    {
        string account = "", day = ServerNow().ToString("yyyy-MM-dd");
        try { var chars = ὪὮὣὫὮὮὣὩὥὯὠ.ὣὥὫὤὦὡὨὢὮὩὧ; if (chars != null && chars.Count > 0) account = chars.Min(c => c.InvenIndex).ToString(); } catch { }
        if (boughtLog == null)
            try { if (boughtFile != null && File.Exists(boughtFile)) boughtLog = JObject.Parse(File.ReadAllText(boughtFile)); } catch { }
        if (boughtLog == null || (string)boughtLog["account"] != account || (string)boughtLog["day"] != day || !(boughtLog["shops"] is JObject))
            boughtLog = new JObject { { "account", account }, { "day", day }, { "shops", new JObject() } };
        return (JObject)boughtLog["shops"];
    }

    // -1 = 今天还没读到过这家店
    static int Bought(JObject log, HashSet<int> cachedShops, int shop, int product)
    {
        ProductDBInfo db = null;
        try { db = ὠὭὪὣὠὣὭὭὭὨὭ.ὫὯὬὥὢὣὡὮὮὭὩ(shop, product); } catch { }
        if (db != null) return db.BuyCount;
        if (cachedShops.Contains(shop)) return 0;   // 店的信息在、没有这件的记录 = 今天没买过
        var saved = log[shop.ToString()] as JObject;
        if (saved == null) return -1;
        var n = saved[product.ToString()];
        return n == null ? 0 : (int)n;
    }

    static void BoughtSave(JObject log, HashSet<int> cachedShops)
    {
        if (boughtFile == null || cachedShops.Count == 0) return;
        try
        {
            foreach (int shop in cachedShops)
            {
                var row = new JObject();
                foreach (var p in ὠὭὪὣὠὣὭὭὭὨὭ.ὤὮὡὠὣὪὫὡὪὪὦ(shop).ProductInfo) if (p != null && p.BuyCount > 0) row[p.Id.ToString()] = p.BuyCount;
                log[shop.ToString()] = row;
            }
            Publish(boughtFile, boughtLog.ToString(Formatting.None));
        }
        catch { }
    }

    // 整张表的全部行（SQLite「Select * From 表」，ὪὯὥὤὭὧὭὢὦὭὥ.cs:1390）。
    // 不用游戏的 GetTableDictionary：它拿查询结果第 0 列当键（:1463），第 0 列不是唯一 id 的表（商品表的 groupId 等）会撞键整张抛错（12-19 实机）。
    internal static List<T> Rows<T>(string name) where T : Google.Protobuf.IMessage<T>, new()
    {
        if (!DbLoaded("common")) throw new InvalidOperationException("公共表库还没加载");
        var list = ὪὯὥὤὭὧὭὢὦὭὥ.ὤὬὬὦὫὮὠὤὦὥὬ<T>(ὩὠὪὧὦὤὣὯὩὨὠ.DB_COMMON, name);
        return list == null ? new List<T>() : list.Where(r => r != null).ToList();   // 复制一份（游戏的列表来自对象池）
    }

    // 表里重复的键：记下来（trade-data.json 的 tableDupes），不悄悄丢；同键保留第一行，要全部行的地方用 Rows
    internal static readonly Dictionary<string, int> Dupes = new Dictionary<string, int>();

    internal static Dictionary<int, T> Table<T>(string name, Func<T, int> key) where T : Google.Protobuf.IMessage<T>, new()
    {
        var result = new Dictionary<int, T>();
        int dupes = 0;
        foreach (var row in Rows<T>(name))
        {
            int k = key(row);
            if (result.ContainsKey(k)) dupes++;
            else result.Add(k, row);
        }
        lock (Dupes) { if (dupes > 0) Dupes[name] = dupes; else Dupes.Remove(name); }
        return result;
    }

    // 商品：同一个商品 Id 可能出现在好几家店，按（店 GroupId，商品 Id）查
    internal static Dictionary<long, ProductTable> Products()
    {
        var result = new Dictionary<long, ProductTable>();
        int dupes = 0;
        foreach (var row in Rows<ProductTable>("ProductTable"))
        {
            long k = ProductKey(row.GroupId, row.Id);
            if (result.ContainsKey(k)) dupes++;
            else result.Add(k, row);
        }
        lock (Dupes) { if (dupes > 0) Dupes["ProductTable(店+商品)"] = dupes; else Dupes.Remove("ProductTable(店+商品)"); }
        return result;
    }

    internal static long ProductKey(int shop, int product) { return (long)shop * 100000000L + product; }

    static long CrystalNow() { try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(ὬὢὩὮὠὫὨὨὦὦὥ.Catalyst); } catch { return -1; } }   // 天赋神药现有数量，终端算料理做满用

    static long GoldNow() { try { return ὪὮὣὫὮὮὣὩὥὯὠ.ὩὤὫὯὫὩὣὢὠὪὥ(ὬὢὩὮὠὫὨὨὦὦὥ.Gold); } catch { return -1; } }

    static Dictionary<string, int> TableDupes() { lock (Dupes) return new Dictionary<string, int>(Dupes); }

    internal static string Text(int id)
    {
        if (id <= 0) return "";
        try { return AccountSnapshot.Label(id); } catch { return ""; }
    }

    internal static string ItemName(int type, int id) { return Name(type, id); }
    static string Name(int type, int id)
    {
        string name = AccountSnapshot.ItemName(type, id);
        return String.IsNullOrEmpty(name) ? "#" + type + ":" + id : name;
    }

    static int Roll(int kind, int shopId, int elementType, int elementId, int seed, int discount, int premium)
    {
        long total = (long)kind + shopId + elementType + elementId + seed;
        return ὠὠὫὫὤὭὡὦὧὮὯ.ὢὫὡὤὠὨὪὦὡὢὤ(total, 100 - discount, 100 + premium);
    }

    // 当天买价倍率（ShopUI.cs:1132：买 = 1，店 = 商品的 GroupId）；种子为 0 时按表价（100）
    internal static int BuyRate(ProductTable row, int seed)
    {
        if (seed == 0) return 100;
        return Roll(1, row.GroupId, row.ElementType, row.ElementId, seed, row.DiscountRate, row.PremiumRate);
    }

    internal static int SellRate(SellItemTable row, int shopId, int seed, int day)
    {
        if (row.PremiumPriceType == 1 && row.HighPremiumshopId == shopId && row.HighPremiumDay == day) return 100 + row.HighPremiumRate;
        return Roll(2, shopId, row.ElementType, row.ElementId, seed, row.DiscountRate, row.PremiumRate);
    }

    // 食物（5）：料理 / 食材；材料（8）：史莱姆 / 契约书 / 装备材料 / 魔晶（炼金）/ 其他。只对价目表里的行查表，和游戏价目表的分类函数一致
    internal static string Category(SellItemTable row)
    {
        try
        {
            if (row.ElementType == 5)
            {
                var food = ὩὬὪὢὪὢὭὡὯὨὡ.ὮὤὭὥὥὤὢὦὤὮὯ(row.ElementId);
                if (food == null) return "food-other";
                var kind = (ὬὫὪὥὤὣὧὬὯὬὥ)food.ὨὭὧὩὩὤὤὧὨὦὯ;
                return kind == ὬὫὪὥὤὣὧὬὯὬὥ.FT_MATERIAL ? "ingredient" : kind == ὬὫὪὥὤὣὧὬὯὬὥ.FT_COMMON ? "dish" : "food-other";
            }
            if (row.ElementType == 8)
            {
                if (ὦὯὭὢὢὡὪὠὯὩὥ.ὠὫὮὮὨὡὠὮὦὩὣ(row.Id)) return "slime";
                if (ὦὯὭὢὢὡὪὠὯὩὥ.ὢὣὫὪὧὩὮὡὧὮὦ(row.Id)) return "contract";
                var res = ὮὮὮὭὨὬὣὫὮὠὬ.ὠὠὠὣὥὬὥὢὤὬὨ(row.ElementId);
                if (res == null) return "resource";
                var kind = (ὪὬὧὤὣὫὧὭὠὣὤ)res.ὫὯὩὯὭὡὦὡὣὪὪ;
                return kind == ὪὬὧὤὣὫὧὭὠὣὤ.EquipmentMat ? "gear-mat" : kind == ὪὬὧὤὣὫὧὭὠὣὤ.AlchemyMat ? "crystal" : "resource";
            }
        }
        catch { }
        return "other";
    }

    static HashSet<int> PriceListShops(Dictionary<int, ShopTable> shops, List<string> errors)
    {
        try
        {
            var method = typeof(ὪὦὡὣὪὡὫὡὬὢὮ).GetMethod("ὠὧὡὥὠὮὬὠὮὯὡ", BindingFlags.NonPublic | BindingFlags.Static);
            var list = method == null ? null : method.Invoke(null, null) as ShopTable[];
            if (list != null) return new HashSet<int>(list.Select(shop => shop.Id));
            errors.Add("价目表商店清单函数没找到，按全部商店算");
        }
        catch (Exception error) { errors.Add("价目表商店清单读取失败，按全部商店算：" + error.Message); }
        return new HashSet<int>(shops.Keys);
    }


    // 只读、不碰会弹游戏错误窗的取库函数：先看游戏的库连接表里这个库是不是已经开着
    static FieldInfo dbField;
    internal static bool DbLoaded(string name)
    {
        try
        {
            var manager = gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
            if (manager == null) return false;
            if (dbField == null) dbField = typeof(RawDataManager).GetField("ὭὥὠὦὧὯὣὢὦὬὮ", BindingFlags.NonPublic | BindingFlags.Instance);
            var dict = dbField == null ? null : dbField.GetValue(manager) as System.Collections.IDictionary;
            if (dict == null || !dict.Contains(name)) return false;
            object connection = dict[name];
            if (connection == null) return false;
            var state = connection.GetType().GetProperty("ὫὯὭὬὮὡὠὯὩὩὮ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (state == null) return true;
            object value = state.GetValue(connection, null);
            return value != null && value.ToString() == "Open";
        }
        catch { return false; }
    }

    internal static bool PackLoaded(int packId) { return packId > 0 && DbLoaded("pack" + packId); }

    // ---------- 没进过的卡带：临时打开它的库读完再关上（12-19，助手 0.1.31） ----------
    // 卡带库 = 游戏补丁目录（persistentDataPath/Data/t，NetworkManager.GetPachedGameDataPath）里的加密 SQLite，文件名是「pack编号_v版本」的哈希
    // （ὪὯὥὤὭὧὭὢὦὭὥ.ὤὧὧὤὤὪὤὪὥὣὬ）。游戏进卡带时用 ὪὩὦὬὦὭὯὫὥὦὭ.ὣὪὫὩὦὮὠὭὪὩὯ(卡带, 回调)：库没开就 RawDataManager.DBLoad 同步打开；
    // 排行榜界面（TotalRankContentLoopItem.cs:337）也是不进卡带直接打开别的卡带库。这里照用同一个函数，不改当前卡带（PackManager 不动）。
    // 打开前先确认文件在（文件不在时 SQLite 会新建空库，不能碰）；读完在同一帧里关掉并从连接表删掉（名字表多一条、旧版本文件被删，同玩家进卡带）。
    internal static string PackFile(int packId)
    {
        string name = "pack" + packId, hashed = null;
        try
        {
            var names = gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ.ὦὡὧὨὭὪὯὪὡὠὯ;
            if (names == null || !names.TryGetValue(name, out hashed)) hashed = null;
        }
        catch { hashed = null; }
        // 和游戏算法一样；这里只为确认文件在，不调 ὤὧὧὤὤὪὤὪὥὣὬ。之后真打开时游戏的 DBLoad 内部会调它（往名字表加一条、删上一版本的旧文件），和玩家自己进卡带时一样
        if (hashed == null) hashed = ὠὠὫὫὤὭὡὦὧὮὯ.ὮὩὭὧὦὮὧὤὮὤὣ(name + "_v" + ὠὢὠὥὠὭὨὥὡὫὭ.ὮὩὡὧὨὨὭὨὪὢὬ);
        return ὠὠὫὫὤὭὡὦὧὮὯ.ὬὣὭὫὨὥὮὣὣὥὦ(gamfs.Singleton<BDNetwork.NetworkManager>.ὯὥὣὭὮὡὯὠὨὭὦ.GetPachedGameDataPath(), hashed);
    }

    // 读卡带 packId 的库：已开着直接读；没开就临时打开、读、关上。返回 "" = 读了，否则是没读的原因
    internal static string WithPack(int packId, Action read)
    {
        if (packId <= 0) return "卡带编号不对";
        if (PackLoaded(packId)) { read(); return ""; }
        if (!GameReady()) return "不在大厅 / 野外";
        var net = gamfs.Singleton<BDNetwork.NetworkManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
        if (net == null || net.GetGameDataMode(true) != BDNetwork.NetworkManager.ὣὠὮὢὢὠὦὥὫὬὮ.ServerGameData) return "游戏不是从补丁目录读数据（开发模式），不打开";
        string file;
        try { file = PackFile(packId); } catch (Exception error) { return "算不出库文件名：" + error.Message; }
        if (!File.Exists(file)) return "库文件还没下载（" + Path.GetFileName(file) + "）";
        string name = "pack" + packId;
        var manager = gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ;
        if (dbField == null) dbField = typeof(RawDataManager).GetField("ὭὥὠὦὧὯὣὢὦὬὮ", BindingFlags.NonPublic | BindingFlags.Instance);
        var dict = dbField == null ? null : dbField.GetValue(manager) as System.Collections.IDictionary;
        if (dict == null) return "读不到游戏的库连接表";
        bool hadKey = dict.Contains(name);
        try
        {
            ὪὩὦὬὦὭὯὫὥὦὭ.ὣὪὫὩὦὮὠὭὪὩὯ(packId, null);   // 游戏进卡带时的「库没开就打开」（同步）
            if (!PackLoaded(packId)) return "游戏没打开这张卡带的库";
            read();
            return "";
        }
        finally
        {
            // 同一帧里关回去：游戏不会在中间用到它
            try
            {
                if (PackLoaded(packId)) manager.DisconnectionDB(name);
                if (!hadKey && dict.Contains(name)) dict.Remove(name);
            }
            catch { }
        }
    }

    // 进了大厅 / 野外、公共库开着才采集（标题界面、加载中整段不跑）
    internal static bool GameReady()
    {
        try { return GameFieldManager.ὯὥὣὭὮὡὯὠὨὭὦ != null && DbLoaded("common"); }
        catch { return false; }
    }

    static object Build(List<ItemDBInfo> items)
    {
        var errors = new List<string>();
        DateTime serverNow = ServerNow();
        int day = serverNow.Day;
        int seed = ShopSeed();

        var owned = new Dictionary<long, long>();
        if (items != null)
            foreach (var item in items)
            {
                if (item == null || (item.Type != 5 && item.Type != 8)) continue;
                long k = (long)item.Type << 32 | (uint)item.Id;
                long have;
                owned.TryGetValue(k, out have);
                owned[k] = have + item.Count;
            }
        Func<int, int, long> ownedOf = (type, id) => { long n; return owned.TryGetValue((long)type << 32 | (uint)id, out n) ? n : 0; };

        // 卡带
        var packs = new Dictionary<int, object>();
        var packNames = new Dictionary<int, string>();
        try
        {
            foreach (var pack in ὤὪὬὫὩὤὬὮὦὧὠ.ὫὫὭὥὧὢὧὫὩὭὫ)
            {
                if (pack == null || packNames.ContainsKey(pack.Id)) continue;
                string tag = "";
                try { tag = ὯὦὢὠὮὩὥὩὪὭὭ.ὠὡὨὧὫὢὤὯὨὦὡ(pack) ?? ""; } catch { }
                packNames[pack.Id] = Text(pack.PackNameTextId);
                packs[pack.Id] = new { id = pack.Id, name = packNames[pack.Id], tag, type = pack.PackType, number = pack.PackDisplayNumber, hide = pack.PackHide, shopMap = pack.ShopMapId };
            }
        }
        catch (Exception error) { errors.Add("卡带表读取失败：" + error.Message); }

        // 商店
        var shops = new Dictionary<int, ShopTable>();
        try { shops = Table<ShopTable>("ShopTable", row => row.Id); }
        catch (Exception error) { errors.Add("商店表读取失败：" + error.Message); }
        var listed = PriceListShops(shops, errors);
        boughtShops = shops.Keys.ToArray();
        var cachedShops = new HashSet<int>();
        foreach (int id in boughtShops) try { if (ὠὭὪὣὠὣὭὭὭὨὭ.ὤὮὡὠὣὪὫὡὪὪὦ(id) != null) cachedShops.Add(id); } catch { }
        var shopOut = shops.Values.OrderBy(shop => shop.Id).Select(shop => {
            ShopDBInfo cache = null;
            try { cache = ὠὭὪὣὠὣὭὭὭὨὭ.ὤὮὡὠὣὪὫὡὪὪὦ(shop.Id); } catch { }
            string pack;
            packNames.TryGetValue(shop.PackId, out pack);
            return (object)new { id = shop.Id, packId = shop.PackId, pack = pack ?? "", npc = Text(shop.NpcLocalTextId), map = Text(shop.MapNameTextId), shopType = shop.ShopType,
                resetTerm = shop.ResetTermType, resetCount = shop.ResetCount, startDay = shop.StartDay, priceList = listed.Contains(shop.Id),
                priceType = shop.PriceType.ToArray(), priceId = shop.PriceId.ToArray(), cached = cache != null, reach = GearAssistant.TradeShopReachable(shop), remainSec = cache == null ? -1 : cache.ShopRemainTime };
        }).ToArray();
        var rateShops = listed.Where(shops.ContainsKey).OrderBy(id => id).ToArray();

        // 出售（收购）表
        var sellOut = new List<object>();
        try
        {
            foreach (var row in Table<SellItemTable>("SellItemTable", r => r.Id).Values.OrderBy(r => r.Id))
            {
                bool onList = row.PremiumPriceType == 1 && row.ElementType != 10;
                object today = null;
                if (seed != 0 && onList && rateShops.Length > 0)
                {
                    var rates = rateShops.Select(shop => new { shop, rate = SellRate(row, shop, seed, day) }).OrderByDescending(x => x.rate).ThenBy(x => x.shop).ToArray();
                    today = new { best = rates[0].shop, rate = rates[0].rate, price = (long)row.PriceCount * rates[0].rate / 100,
                        top = rates.Take(3).Select(x => new[] { x.shop, x.rate }).ToArray() };
                }
                sellOut.Add(new { id = row.Id, type = row.ElementType, itemId = row.ElementId, unit = row.ElementCount, name = Name(row.ElementType, row.ElementId),
                    category = onList ? Category(row) : "other", listed = onList, priceType = row.PriceType, priceId = row.PriceId, price = row.PriceCount,
                    premium = row.PremiumRate, discount = row.DiscountRate, premiumType = row.PremiumPriceType,
                    highDay = row.HighPremiumDay, highRate = row.HighPremiumRate, highShop = row.HighPremiumshopId,
                    owned = ownedOf(row.ElementType, row.ElementId), today });
            }
            FormulaCheck(seed, day, rateShops, errors);
        }
        catch (Exception error) { errors.Add("出售表读取失败：" + error.Message); }

        // 商品（商人卖给玩家的）：GroupId = 店编号
        var productOut = new List<object>();
        try
        {
            var favorites = ὠὭὪὣὠὣὭὭὭὨὭ.ὯὯὮὭὪὠὩὠὪὣὨ() ?? new Dictionary<int, HashSet<int>>();
            var boughtLogDay = BoughtToday();
            foreach (var row in Products().Values.Where(r => shops.ContainsKey(r.GroupId)).OrderBy(r => r.GroupId).ThenBy(r => r.Id))
            {
                HashSet<int> fav;
                int rate = seed != 0 ? Roll(1, row.GroupId, row.ElementType, row.ElementId, seed, row.DiscountRate, row.PremiumRate) : 0;
                productOut.Add(new { id = row.Id, shop = row.GroupId, type = row.ElementType, itemId = row.ElementId, unit = row.ElementCount, name = Name(row.ElementType, row.ElementId),
                    priceType = row.PriceType, priceId = row.PriceId, price = row.PriceCount, buyMax = row.BuyMaxCount, bought = Bought(boughtLogDay, cachedShops, row.GroupId, row.Id),
                    noBargain = row.NoBargain, premium = row.PremiumRate, discount = row.DiscountRate, reputation = row.ReputationType,
                    favorite = favorites.TryGetValue(row.GroupId, out fav) && fav != null && fav.Contains(row.Id),
                    rate, todayPrice = rate > 0 ? (int)((float)(row.PriceCount * rate) / 100f) : 0, owned = ownedOf(row.ElementType, row.ElementId) });
            }
        }
        catch (Exception error) { errors.Add("商品表读取失败：" + error.Message); }
        try { BoughtSave(BoughtToday(), cachedShops); } catch { }

        // 料理配方：材料按食物（5）查，查不到再按材料（8）
        // 食谱页签用：学没学会、游戏「获取途径」弹窗的文字、餐厅客人招待几次送哪张
        var recipeOut = new List<object>();
        try
        {
            var acquires = new Dictionary<int, ItemAcquireTable>();
            try { acquires = Table<ItemAcquireTable>("ItemAcquireTable", r => r.Id); } catch (Exception error) { errors.Add("获取途径表读取失败：" + error.Message); }
            var meets = RecipeMeets(errors);
            foreach (var row in Table<CookingTable>("CookingTable", r => r.Id).Values.OrderBy(r => r.Id))
            {
                var mats = new List<object>();
                for (int i = 0; i < row.MaterialItemId.Count; i++)
                {
                    int id = row.MaterialItemId[i];
                    if (id <= 0) continue;
                    long have5 = ownedOf(5, id), have8 = ownedOf(8, id);
                    string name5 = AccountSnapshot.ItemName(5, id);
                    int type = !String.IsNullOrEmpty(name5) || have5 > 0 ? 5 : 8;
                    mats.Add(new { type, id, count = i < row.MaterialItemCount.Count ? row.MaterialItemCount[i] : 0, name = type == 5 && !String.IsNullOrEmpty(name5) ? name5 : Name(type, id), owned = type == 5 ? have5 : have8 });
                }
                object meet;
                meets.TryGetValue(row.Id, out meet);
                var sources = row.ItemAcquireId.Where(acquires.ContainsKey).Distinct().Select(id => new { title = AccountSnapshot.AcquireLabel(acquires[id].AcquireTitleTextId), desc = AccountSnapshot.AcquireLabel(acquires[id].AcquireDescTextId) }).ToArray();
                recipeOut.Add(new { learned = RecipeLearned(row.Id), sources, meet, id = row.Id, name = Text(row.RecipeNameTextId), resultId = row.ResultItemId, resultCount = row.ResultItemCount, result = Name(5, row.ResultItemId),
                    resultOwned = ownedOf(5, row.ResultItemId), grade = row.Grade, talentLevel = row.TalentLevel, packId = row.PackId, materials = mats });
            }
        }
        catch (Exception error) { errors.Add("料理表读取失败：" + error.Message); }

        // 地图可获得（游戏地图界面「本图奖励」同一份表）：只留食物 / 材料
        var mapOut = new List<object>();
        try
        {
            var maps = Table<MapTable>("MapTable", r => r.Id);
            var boxes = Table<RandomBoxTable>("RandomBoxTable", r => r.Id);
            var groups = Table<RewardGroupTable>("RewardGroupTable", r => r.Id);
            foreach (var row in Rows<MapRewardTable>("MapRewardTable").OrderBy(r => r.PackId).ThenBy(r => r.MapId).ThenBy(r => r.Id))
            {
                if (row.RewardType == 0) continue;
                var got = new List<object>();
                if (row.RewardType == 9)
                {
                    RandomBoxTable box; RewardGroupTable group;
                    if (boxes.TryGetValue(row.RewardId, out box) && groups.TryGetValue(box.RewardGroupId, out group))
                        for (int i = 0; i < group.ItemId.Count; i++)
                        {
                            int type = i < group.ItemType.Count ? group.ItemType[i] : 0;
                            if (type != 5 && type != 8) continue;
                            got.Add(new { type, id = group.ItemId[i], count = i < group.ItemCount.Count ? group.ItemCount[i] : 0, ratio = i < group.Ratio.Count ? group.Ratio[i] : 0, name = Name(type, group.ItemId[i]) });
                        }
                }
                else if (row.RewardType == 5 || row.RewardType == 8)
                    got.Add(new { type = row.RewardType, id = row.RewardId, count = row.RewardInfoCount, ratio = 0, name = Name(row.RewardType, row.RewardId) });
                if (got.Count == 0) continue;
                MapTable map;
                maps.TryGetValue(row.MapId, out map);
                string pack;
                packNames.TryGetValue(row.PackId, out pack);
                mapOut.Add(new { id = row.Id, packId = row.PackId, pack = pack ?? "", mapId = row.MapId, map = map == null ? "" : Text(map.MapNameTextId),
                    acquire = row.RewardAcquireType.ToArray(), inside = row.InsideMapId.ToArray(), items = got });
            }
        }
        catch (Exception error) { errors.Add("地图奖励表读取失败：" + error.Message); }

        // 吸收（D 阶段）：吸收天赋收集的是野外奖励物件（pack 表 FieldRewardObjectTable → FieldRewardObjectGroupTable → RewardGroupTable），
        // 只算普通宝箱（1）和隐藏宝箱（3）这两类（TalentSkillManager 吸收只收这两类）；每张图列物件数和能出的食物 / 材料
        var absorbOut = new List<object>();
        var stealOut = new List<object>();
        object packDbs = null;
        try
        {
            // 只用卡带设计缓存（PackCache，0.1.31）：这里不打开任何库；没缓存的卡带由助手每秒扫一张（MapPackTick），扫完 trade-data 跟着重写。
            // 未解锁的卡带不扫、不列进吸收 / 偷窃
            var locked = new List<int>();
            var pending = new List<string>();
            var failed = new List<object>();
            int ready = 0, empty = 0, waiting = 0;
            foreach (var packId in packNames.Keys.OrderBy(x => x))
            {
                string why;
                var e = PackCache.Peek(packId, out why);
                if (e == null) { if (why == "未解锁") locked.Add(packId); else { pending.Add(packId + "（" + why + "）"); if (why == "等待扫描") waiting++; else failed.Add(new { pack = packId, name = packNames[packId], why }); } continue; }
                ready++;
                if (PackCache.Empty(e)) empty++;
                foreach (var x in (JArray)e["absorb"]) absorbOut.Add(x);
                foreach (var x in (JArray)e["steal"]) stealOut.Add(x);
            }
            packDbs = new { unlocked = ready + pending.Count, ready, empty, locked = locked.Count, lockedPacks = locked, pending, waiting, failed, hits = PackCache.Hits, scans = PackCache.Scans };
            // 扫描进度和扫失败的卡带由终端单独显示（进度条 / 可折叠列表），不进 errors
        }
        catch (Exception error) { errors.Add("吸收 / 偷窃表读取失败：" + error.Message); }

        var favoriteOut = new List<object>();
        try
        {
            var favorites = ὠὭὪὣὠὣὭὭὭὨὭ.ὯὯὮὭὪὠὩὠὪὣὨ();
            if (favorites != null) foreach (var pair in favorites.OrderBy(p => p.Key)) favoriteOut.Add(new { shop = pair.Key, products = pair.Value == null ? new int[0] : pair.Value.OrderBy(x => x).ToArray() });
        }
        catch (Exception error) { errors.Add("收藏读取失败：" + error.Message); }

        object talents = null;
        try { talents = TradeTalent.Export(TradeTalent.Check()); } catch (Exception error) { errors.Add("天赋体检失败：" + error.Message); }

        return new
        {
            kind = "trade-data", schema = Schema, talents, tableDupes = TableDupes(), crystal = CrystalNow(), gold = GoldNow(), generator = GearAssistant.AssistantVersion, client = ClientLock.Mvid,
            at = DateTime.UtcNow.ToString("o"), serverNow = serverNow.ToString("yyyy-MM-ddTHH:mm:ss"), serverDay = day, serverDate = serverNow.ToString("yyyy-MM-dd"),
            seed, seedKnown = seed != 0, seedSource = SeedSource, formulaCheck,
            packs = packs.Values.ToArray(), shops = shopOut, sell = sellOut, products = productOut, recipes = recipeOut, mapRewards = mapOut, absorbRewards = absorbOut, packDbs, stealNpcs = stealOut, favorites = favoriteOut,
            errors
        };
    }

    // 学会了没有（料理界面只列学会的，CookingSelectUI.SetRecipeList 用的同一份名单）；名单登录时拉，还没到（空的）返回 null = 不知道
    internal static bool? RecipeLearned(int recipeId)
    {
        try
        {
            var list = ὮὤὥὭὫὮὨὢὥὨὡ.ὤὤὫὧὪὭὢὧὧὡὠ;
            return list == null || list.Count == 0 ? (bool?)null : list.Contains(recipeId);
        }
        catch { return null; }
    }

    // 格鲁菲餐厅的客人手册：招待同一位客人满几次送食谱（CafeteriaCustomerNoteLoopScrollItem 同一套）。have = 已招待几次，手册还没拉到时是 -1
    static Dictionary<int, object> RecipeMeets(List<string> errors)
    {
        var result = new Dictionary<int, object>();
        try
        {
            int need = ὭὢὣὮὣὬὠὧὠὠὮ.ὯὢὯὩὪὭὬὣὧὥὡ.CafeteriaNoteConditionValue;
            bool loaded = ὧὪὩὢὯὧὯὢὣὨὥ.ὥὣὫὡὬὬὫὡὤὩὢ != null;
            var costumes = Table<CostumeTable>("CostumeTable", r => r.Id);
            foreach (var row in Rows<CafeteriaCostumeTable>("CafeteriaCostumeTable"))
            {
                if (row.RewardType != 7 || result.ContainsKey(row.RewardId)) continue;   // 7 = 食谱
                CostumeTable costume;
                costumes.TryGetValue(row.CostumeId, out costume);
                int have = 0;
                bool full, got = false;
                if (loaded) ὧὪὩὢὯὧὯὢὣὨὥ.ὣὨὦὪὣὡὫὩὪὫὩ(row.CostumeId, out have, out full, out got);
                result[row.RewardId] = new { costumeId = row.CostumeId, who = costume == null ? "" : ὠὤὫὠὪὢὭὢὯὫὬ.ὥὨὨὠὢὯὬὧὡὮὩ(costume.UseUniqueCharId) == null ? "" : Text(ὠὤὫὠὪὢὭὢὯὫὬ.ὥὨὨὠὢὯὬὧὡὮὩ(costume.UseUniqueCharId).CharNameTextId),
                    costume = costume == null ? "" : Text(costume.CostumeNameTextId), have = loaded ? have : -1, need, got };
            }
        }
        catch (Exception error) { errors.Add("餐厅客人表读取失败：" + error.Message); }
        return result;
    }

    // 拿游戏自己的倍率函数抽查前 20 行，确认我们复刻的公式和游戏算的一样（种子变了才查一次）
    static void FormulaCheck(int seed, int day, int[] shops, List<string> errors)
    {
        if (seed == 0 || seed == checkedSeed || shops.Length == 0) return;
        checkedSeed = seed;
        int same = 0, total = 0;
        string first = "";
        try
        {
            foreach (var row in gamfs.Singleton<RawDataManager>.ὯὥὣὭὮὡὯὠὨὭὦ.GetSaleMarketItemList().Take(20))
            {
                int shop = shops[total % shops.Length];
                var sellRow = new SellItemTable { Id = row.ὮὯὣὨὬὮὣὨὮὭὩ, ElementType = row.ὯὭὡὨὪὨὣὥὨὪὤ, ElementId = row.ὢὨὠὯὪὨὯὣὧὫὦ, PremiumRate = row.ὮὬὨὩὥὤὮὤὡὧὨ,
                    DiscountRate = row.ὢὪὩὦὫὤὯὬὨὮὮ, PremiumPriceType = row.ὠὠὭὧὧὩὮὭὥὠὬ, HighPremiumRate = row.ὧὨὬὯὥὯὬὫὦὣὨ, HighPremiumDay = row.ὣὥὦὥὧὬὮὡὯὯὣ, HighPremiumshopId = row.ὧὫὬὣὠὡὪὮὤὤὤ };
                int ours = SellRate(sellRow, shop, seed, day);
                int game = ὠὭὪὣὠὣὭὭὭὨὭ.ὣὥὧὯὧὯὬὮὪὫὮ(seed, ὤὯὯὢὥὡὣὪὣὦὯ.Sell, shop, row);
                total++;
                if (ours == game) same++;
                else if (first.Length == 0) first = "出售 " + row.ὮὯὣὨὬὮὣὨὮὭὩ + " 店 " + shop + "：复刻 " + ours + "，游戏 " + game;
            }
            formulaCheck = new { seed, total, same, first };
            if (same != total) errors.Add("倍率公式抽查不一致：" + first);
        }
        catch (Exception error) { formulaCheck = new { seed, total, same, first = "抽查出错：" + error.Message }; }
    }
}
