using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// 魂之盘自动打 · 流程（助手 0.1.6）。一直打到当前赛季的大关全部通关，局数上限只是保险。0.1.11 起还能指定大关（pick：通关一次就停）和从头重打（redo：每个大关再通关一次，
// 进度按赛季存在 data["redo"]，停下、关游戏后接着打，换季作废）；已通关的大关只有这两种目标才会再进，走的是游戏自己的「重新挑战」。这里只有「看局面 → 问决策 → 一步一步做 → 核对」的顺序和停手规则，
// 不引用任何游戏类型：碰游戏的部分是 SoulAutoGame 的实现（SoulAuto.cs），离线测试换成假的实现就能整局跑。
// 停手规则：服务器拒绝、超时、界面不是预期的、局面被手动改过、决策和局面对不上 → 一律停下写日志，不重发请求。
// 金币和决策预计的不一样（说明模拟器的价格规则有出入）时不继续照旧计划做：每局允许重新读局面再问一次，第二次就停。

// 说给玩家听的一律叫「第 N 大关」（和页面 bd2-soul.js 的 gate 同一个算法），关卡组编号只在开局那行日志里写。
// 停手：Level 0 正常结束，1 要玩家看一眼，2 出错
public sealed class SoulHalt : Exception
{
    public readonly int Level;
    public SoulHalt(string message, int level) : base(message) { Level = level; }
}

public abstract class SoulAutoGame
{
    public const string Lobby = "大厅", Shop = "商店", Battle = "战斗", Result = "结算", Broken = "未打完", Outside = "别处";

    public abstract float Now { get; }                    // 现实时间（秒）
    public abstract bool Paused { get; }                  // 玩家在战斗里点了暂停：不计超时
    public abstract string Where();                       // 上面六个之一；Outside = 不在魂之盘的地图里；切换中或魂之盘里别的界面 = ""
    public abstract bool Busy();                          // 还有魂之盘请求没回应、界面正在载入、玩家正在拖东西
    public abstract string Trouble();                     // 必须马上停的原因；没有 = ""
    public abstract string StartBlock();                  // 停在现在这个界面能不能开始，不能就说原因。不许读赛季表
    // 不在赛季里。会读赛季表：表是登录后服务器才下发的，没到就读，游戏会弹错误窗。所以只许下面的流程调，先确认过界面；SeasonNow、Season、NextGroup 同样
    public abstract bool OffSeason();
    public abstract int SeasonNow();                      // 现在是第几季（每季编号不同，大关编号各季会重复）
    public abstract int Replies(string kind);             // 这一种请求成功回应过几次
    public abstract JObject Read();                       // { play, shop, items, deck }，格式同 soul-wager.jsonl
    public abstract int NextGroup(out string why);        // 当前赛季下一组能打的；没有 = 0 并说明原因
    public abstract JObject CostumeLevels(out string why);// 全部服装的破度 { "服装 id": 破度 }（强化上限就是它）；读不到 = null 和原因
    public abstract JObject Season();                     // { id, groups: [[大关, 通关了没有 0/1, 现在能不能进 0/1]…] }，只在魂之盘的大厅和商店读
    public abstract string TravelBlock();                 // 在别处时，现在不能去魂之盘的原因；空 = 可以去
    public abstract void Travel();                        // 别处 → 魂之盘大厅（和游戏自己的内容捷径走同一个函数）
    public abstract JObject LastEnd();                    // 最近一次结算 { win, life, next, cleared, first, coin }；first = 服务器说这是不是首次通关
    public abstract float RefreshGap { get; }             // 游戏自己的刷新冷却（秒）

    public abstract void Enter(int group, bool again);    // again：已经通关的大关也进（游戏的「重新挑战」），只在玩家指定大关或从头重打时
    public abstract void Resume();                        // 大厅 → 进行中那一局的商店
    public abstract void ToLobby();
    public abstract void GiveUp();
    public abstract void SaveDeck(JArray deck);
    public abstract void Buy(int slot);
    public abstract void Sell(long inven);
    public abstract void Upgrade(long inven);
    public abstract void Lock(int slot, bool on);
    public abstract void Refresh();
    public abstract void StartBattle();
    public abstract void LeaveResult(string how);         // next / retry / exit；"" = 哪个按钮亮着点哪个
    public abstract void Redraw();                        // 数据改完后让画面跟上

    public abstract string Ask(JObject question);         // 交给终端里的决策程序，返回编号
    public abstract JObject Answer(string id);            // 还没接手 = null；{ state: working / done, result }
    public abstract void Log(string text);
    public abstract void Save(JObject data);
}

public sealed class SoulAutoCore
{
    public const int DefaultLimit = 60, MaxLimit = 300;
    public const string OffSeasonText = "现在不在魂之盘赛季时间里";
    public const string Pick = "pick", Redo = "redo";     // 目标：只打选定的大关；从头重打。"" = 打还没通关的
    public const string GoalNote = "通关奖励每个大关只在首次通关时发一次（游戏里的说明），重打没有；每周任务「挑战魂之盘战斗」写的是任意棋盘都算，重打应该也计数，还没实测。游戏的确认窗把重新挑战叫「重置通关记录」，重打没打完会不会影响原来的通关标记，也还没实测。";
    public const float StepGap = 1f;                      // 两步操作之间至少隔这么久
    const int MaxDrift = 1, MaxUndone = 2, MaxAsks = 80, KeepRuns = 300;

    readonly SoulAutoGame game;
    readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
    readonly JObject data;                                // 存盘：limit、own（自动打开的那一局）、runs（每局怎么结束的）、season（上次在大厅看到的）、session（最近一次开着的汇总）、
                                                          // redo（从头重打这一趟：at、season 第几季、groups 全部大关、done 这一趟通关了的、end 打完的时间）

    public bool Running { get; private set; }
    public bool Stopping { get; private set; }
    public bool Choice { get; private set; }              // 有一局不是自动打开的，等玩家选「接着打」还是「放弃重开」
    public string Status { get; private set; }
    public string Step { get; private set; }
    public int Level { get; private set; }
    public int Done { get; private set; }                 // 这次开着已经打完几局
    public DateTime StartedAt { get; private set; }
    public DateTime EndedAt { get; private set; }
    public string Goal { get; private set; }              // 最近一次开始时的目标；玩家选「接着打 / 放弃」之后不变
    public int Group { get; private set; }                // Goal 是 pick 时选定的大关

    JObject place;                                        // 最近一次读到的 play（给界面显示）
    JToken info;                                          // 最近一次决策的 info
    string expect;                                        // 上一步做完后的局面；下一步之前对不上 = 有人动过
    string mode;
    string choiceSig;                                     // 要玩家选的是哪一局：选完发现局面又变了就重新问
    bool ownNoted;                                        // 这次开着已经写过一次服装破度从哪来
    bool giveupSure;                                      // 已经核对过要放弃的就是玩家选的那一局
    bool arrived;                                         // 这次已经进到魂之盘：之后再跑到别处就是有人带走了，停手
    float lastOp, lastRefresh, nextSeason;
    bool offSeason;
    bool fresh, aimed, reached;                           // fresh：从头重打要新开一趟；aimed：这次开着已经定好打什么；reached：选定的大关已经通关
    int seasonNow;                                        // 最近一次读到的第几季；0 = 这次开游戏还没读到
    string[] choices;                                     // 要玩家选的两个按钮写什么：接着打、放弃
    int asks, drift, undone;                              // drift：这一局金币对不上的次数；undone：连续几手因为决策给错顺序没做完

    public SoulAutoCore(SoulAutoGame game, JObject saved)
    {
        this.game = game;
        data = saved ?? new JObject();
        if (!(data["runs"] is JArray)) data["runs"] = new JArray();
        Status = ""; Step = ""; Goal = "";
    }

    public int Limit
    {
        get { var v = data["limit"]; return v == null || v.Type != JTokenType.Integer ? DefaultLimit : Math.Max(1, Math.Min(MaxLimit, (int)v)); }
        set { data["limit"] = Math.Max(1, Math.Min(MaxLimit, value)); game.Save(data); }
    }

    JObject Own { get { return data["own"] as JObject; } }
    public JObject Trip { get { return data["redo"] as JObject; } }   // 从头重打这一趟；没有 = null
    public bool TripOpen { get { return Trip != null && Trip["end"] == null; } }

    // 现在不能开始的原因；空 = 可以。心跳和界面每半秒问一次，标题画面也会问到：先确认人在地图、主菜单或魂之盘里，再查赛季
    public string Block()
    {
        string block = game.StartBlock();
        if (block != "") return block;
        if (game.OffSeason()) return OffSeasonText;
        Notice();
        return "";
    }

    // 没在打的时候顺便看一眼现在是第几季；人在大厅就把通关情况也记下来，选大关要用
    void Notice()
    {
        if (Running) return;
        int id = game.SeasonNow();
        if (id <= 0) return;
        seasonNow = id;
        if (game.Where() == SoulAutoGame.Lobby && !game.Busy()) NoteSeason();
        else DropOldTrip();
    }

    void NoteSeason()
    {
        var now = game.Season();
        var old = data["season"] as JObject;
        if (((JArray)now["groups"]).Count == 0 && !Running) return;
        if (I(now, "id") > 0) seasonNow = I(now, "id");
        bool same = old != null && I(old, "id") == I(now, "id");
        if (same && JToken.DeepEquals(old["groups"], now["groups"])) { if (Running) data["season"] = now; return; }
        if (same)
            foreach (var row in (JArray)now["groups"])
                if ((int)row[1] == 0 && Cleared(old).Contains((int)row[0])) game.Log(Gate((int)row[0]) + "的通关标记没有了：上次看到是已通关，现在游戏说没通关");
        data["season"] = now;
        DropOldTrip();
        game.Save(data);
    }

    void DropOldTrip()
    {
        if (Trip == null || I(Trip, "season") == seasonNow) return;
        game.Log("换季了，上一季的从头重打进度作废（" + TripText() + "）");
        data["redo"] = null;
        game.Save(data);
    }

    static HashSet<int> Cleared(JToken season)
    {
        var rows = season == null || season.Type != JTokenType.Object ? null : season["groups"] as JArray;
        return new HashSet<int>(rows == null ? new int[0] : rows.Where(row => (int)row[1] != 0).Select(row => (int)row[0]));
    }

    // 「指定大关」「从头重打」现在不能点的原因；空 = 能点。只看记下来的数据，不碰游戏，界面和终端页面都显示这里的话
    public string GoalBlock(string goal, int group)
    {
        if (goal != Pick && goal != Redo) return "";
        var season = data["season"] as JObject;
        var rows = season == null ? null : season["groups"] as JArray;
        if (rows == null || rows.Count == 0) return "还不知道当前赛季有哪些大关：先进一次魂之盘大厅，助手读到后就能选";
        if (seasonNow <= 0) return "还没读到现在是第几季：登录后停在能走动的地图、主菜单或魂之盘大厅，等几秒";
        if (seasonNow != I(season, "id")) return "换季了，还不知道新赛季的通关情况：先进一次魂之盘大厅，助手读到后就能选";
        int index = goal == Redo ? 0 : rows.Select(row => (int)row[0]).ToList().IndexOf(group);
        if (index < 0) return "当前赛季里没有选的这个大关";
        var pick = (JArray)rows[index];
        var cleared = Cleared(season);
        // 规则和大厅的按钮一样；0.1.10 及以前记下的没有第三个数，照同样的规则自己算
        bool open = pick.Count > 2 ? (int)pick[2] != 0 : cleared.Contains((int)pick[0]) || (index == 0 ? cleared.Count == 0 : cleared.Contains((int)rows[index - 1][0]));
        return open ? "" : index == 0 ? Gate((int)pick[0]) + "现在进不去，游戏里可能还是上一季的记录：离开魂之盘再进一次大厅" : Gate((int)pick[0]) + "还没解锁：要先通关" + Gate((int)rows[index - 1][0]);
    }

    // 当前赛季的大关 [编号, 以前通关过没有]，界面列按钮用
    public List<int[]> SeasonGroups
    {
        get
        {
            var season = data["season"] as JObject;
            return season == null ? new List<int[]>() : ((JArray)season["groups"]).Select(row => new[] { (int)row[0], (int)row[1] }).ToList();
        }
    }

    // 玩家叫「第 1～5 大关」，游戏里是关卡组编号，每季五个
    static string Gate(int d) { return "第 " + ((d - 1) % 5 + 1) + " 大关"; }
    static string Gates(IEnumerable<int> ids) { return "第 " + string.Join("、", ids.Select(d => ((d - 1) % 5 + 1).ToString()).ToArray()) + " 大关"; }

    static List<int> Ids(JToken rows) { return rows == null ? new List<int>() : ((JArray)rows).Select(x => (int)x).ToList(); }
    List<int> TripLeft() { var done = Ids(Trip["done"]); return Ids(Trip["groups"]).Where(d => !done.Contains(d)).ToList(); }

    public string TripText()
    {
        if (Trip == null) return "";
        var done = Ids(Trip["done"]);
        var left = TripLeft();
        return left.Count == 0 ? "这一趟 " + done.Count + " 个大关都通关了" : done.Count == 0 ? "这一趟还没有大关通关，从" + Gate(left[0]) + "打起" : "这一趟已通关" + Gates(done) + "，还剩" + Gates(left);
    }

    // 这次的目标，打的时候显示；普通开始没有
    public string GoalText()
    {
        if (Goal == "") return "";
        bool other = place != null && I(place, "d") > 0 && Want() > 0 && I(place, "d") != Want();
        return (Goal == Pick ? "只打" + Gate(Group) + "，通关一次就停" : "从头重打" + (Trip == null ? "" : "：" + TripText())) + (other ? "；现在先打完手里这一局" : "");
    }

    // 现在该打哪个大关；0 = 没有指定，或者要打的都打完了
    int Want()
    {
        if (Goal == Pick) return reached ? 0 : Group;
        return Goal == Redo && Trip != null ? TripLeft().FirstOrDefault() : 0;
    }

    // 手里这一局不是现在要打的大关：接着打、放弃都要玩家说了算
    bool Off(JObject state) { return Goal != "" && Play(state, "d") != Want(); }
    bool Held(JObject state) { return Adopted || Off(state); }

    // 开着时每 5 秒查一次赛季，只在大厅和商店查；打着的那一场不打断
    bool SeasonOver()
    {
        string where = game.Where();
        if (game.Now >= nextSeason && (where == SoulAutoGame.Lobby || where == SoulAutoGame.Shop))
        {
            nextSeason = game.Now + 5f;
            offSeason = game.OffSeason();
        }
        return offSeason && where != SoulAutoGame.Battle;
    }

    // how："" 正常开始；continue 接着打手里那一局；giveup 先放弃它再开。后两种只在等玩家选的时候有用，目标沿用停下来问之前的
    // goal："" 打当前赛季还没通关的大关；pick 只打 group 这个大关，通关一次就停；redo 从头重打，restart = 不接上次的进度，重新从第 1 大关开始
    public void Start(string how, string goal = "", int group = 0, bool restart = false)
    {
        if (Running) return;
        mode = Choice ? how ?? "" : "";                   // 没在等玩家选的时候，不接受「接着打 / 放弃重开」
        if (mode == "")
        {
            Goal = goal == Pick || goal == Redo ? goal : "";
            Group = Goal == Pick ? group : 0;
            fresh = Goal == Redo && restart;
        }
        aimed = false; reached = false; choices = null;
        Running = true; Stopping = false; Choice = false; Level = 0; Done = 0; drift = 0; asks = 0; undone = 0; expect = null; info = null; place = null; arrived = false; giveupSure = false; ownNoted = false; nextSeason = 0f; offSeason = false;
        StartedAt = DateTime.UtcNow;
        lastOp = lastRefresh = game.Now - 60f;
        stack.Clear();
        stack.Push(Main());
        Say("开始" + (mode == "continue" ? "：接着打手里这一局" : mode == "giveup" ? "：放弃手里这一局，重新开" : "")
            + (Goal == Pick ? "，只打" + Gate(Group) + "，通关一次就停" : Goal == Redo ? "，从头重打，每个大关再通关一次" : "，打到当前赛季的大关全部通关为止") + "，最多 " + Limit + " 局");
        data["session"] = J("at", Stamp(), "limit", Limit, "groups", new JObject(), "goal", Goal, "group", Group);
        game.Save(data);
    }

    // 没能开始：只说原因，上次的结果留着
    public void Refuse(string why)
    {
        if (Running) return;
        Level = 1;
        Say("没开始：" + why);
    }

    public void Stop(string why)
    {
        if (!Running || Stopping) return;
        Stopping = true;
        game.Log("要求停止：" + why);
    }

    // 每帧调一次
    public void Tick()
    {
        if (!Running) return;
        try
        {
            string trouble = game.Trouble();
            if (trouble != "") throw new SoulHalt(trouble, 2);
            if (SeasonOver()) throw new SoulHalt(OffSeasonText, 2);
            if (arrived && game.Where() == SoulAutoGame.Outside) throw new SoulHalt("中途离开了魂之盘（有人带去了别的地图？），停手", 1);
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                var inner = top.Current as IEnumerator;
                if (inner == null) return;                // 等下一帧
                stack.Push(inner);
            }
            Finish("结束", 0);
        }
        catch (SoulHalt halt) { Finish(halt.Message, halt.Level); }
        catch (Exception error) { Finish("出错，已停下：" + (error.InnerException ?? error).Message, 2); }
    }

    void Finish(string message, int level)
    {
        Running = false; Stopping = false;
        stack.Clear();
        Level = level;
        Step = "";
        EndedAt = DateTime.UtcNow;
        Say(message);
        var session = data["session"] as JObject;
        if (session != null)
        {
            session["end"] = Stamp(); session["done"] = Done; session["level"] = level; session["status"] = message; session["stopped"] = StoppedAt();
            foreach (string line in Summary(session)) game.Log(line);
        }
        game.Save(data);
    }

    string StoppedAt()
    {
        return place == null ? "还没进到魂之盘" : I(place, "d") <= 0 ? "没有进行中的一局" : Gate(I(place, "d")) + "第 " + I(place, "s") + " 关，剩 " + I(place, "life") + " 命、" + I(place, "coin") + " 金币";
    }

    // 停下来时写进日志的汇总：打了几局、各大关结果、停在哪里、为什么
    IEnumerable<string> Summary(JObject session)
    {
        var groups = (JObject)session["groups"];
        Func<string, int> sum = key => groups.Properties().Sum(p => I(p.Value, key));
        yield return "汇总：这次打完 " + sum("runs") + " 局（通关 " + sum("clear") + "、命用完 " + sum("dead") + "、主动放弃 " + sum("giveup") + "）";
        if (Goal == Redo && Trip != null) yield return "  从头重打：" + TripText();
        var season = data["season"] as JObject;
        var cleared = Cleared(season);
        var ids = season == null ? groups.Properties().Select(p => int.Parse(p.Name)).ToList() : ((JArray)season["groups"]).Select(row => (int)row[0]).ToList();
        foreach (int id in ids)
        {
            var g = groups[id.ToString()] as JObject;
            string far = g == null ? "" : "没通关，最远第 " + I(g, "best") + " 关";
            yield return "  " + Gate(id) + "：" + (I(g, "clear") > 0 ? I(g, "again") > 0 ? "这次重新通关" : "这次通关" : cleared.Contains(id) ? "以前通关过" + (g == null ? "" : "，这次" + far) : g == null ? "还没打" : far)
                + (g == null ? "" : "；这次 " + I(g, "runs") + " 局，" + I(g, "wins") + " 胜 " + I(g, "losses") + " 败");
        }
        yield return "  停在：" + session["stopped"] + "；原因：" + session["status"];
    }

    void Say(string text) { Status = text; game.Log(text); }

    // ---------- 等待 ----------
    void CheckStop() { if (Stopping) throw new SoulHalt("已停止" + (Done > 0 ? "，这次打完 " + Done + " 局" : ""), 0); }

    // 等条件成立。游戏在后台被系统停住时一帧会隔很久，每帧最多算 1 秒；战斗暂停时不计
    IEnumerator Until(Func<bool> ok, float seconds, string timeout, bool canStop)
    {
        float waited = 0f, last = game.Now;
        while (!ok())
        {
            if (canStop) CheckStop();
            yield return null;
            float now = game.Now;
            if (!game.Paused) waited += Math.Min(1f, Math.Max(0f, now - last));
            last = now;
            if (waited > seconds) throw new SoulHalt(timeout, 2);
        }
    }

    // 等界面和请求都静下来：连续 0.6 秒没有变化
    IEnumerator Settle()
    {
        string where = game.Where();
        float since = game.Now;
        return Until(() =>
        {
            string now = game.Where();
            if (game.Busy() || now != where || now == "") { where = now; since = game.Now; return false; }
            return game.Now - since >= 0.6f;
        }, 40f, "界面 40 秒没有准备好（不在魂之盘的大厅或商店界面？）", false);
    }

    IEnumerator Gap(float seconds) { return Until(() => game.Now - lastOp >= seconds, seconds + 30f, "等待超时", true); }

    // 发一个请求：隔开上一步、等成功回应、等界面静下来。拒绝由 Trouble 报出来
    IEnumerator Send(string what, string kind, Action call)
    {
        yield return Gap(StepGap);
        CheckStop();
        Step = what;
        int before = game.Replies(kind);
        game.Log(what);
        call();
        lastOp = game.Now;
        yield return Until(() => game.Replies(kind) > before, 20f, what + "：20 秒没有回应，停手（不重发）", false);
        yield return Settle();
        lastOp = game.Now;
    }

    // 换到商店界面：要等到服务器给了这一关的新商店，不能拿上一关留下的来算
    IEnumerator GoShop(string what, Action call)
    {
        yield return Gap(StepGap);
        CheckStop();
        Step = what;
        int shops = game.Replies("IbShopInfoRequest");
        game.Log(what);
        call();
        yield return Until(() => game.Where() == SoulAutoGame.Shop && game.Replies("IbShopInfoRequest") > shops, 60f, what + "：60 秒没进到商店界面", false);
        yield return Settle();
        lastOp = game.Now;
    }

    // ---------- 局面 ----------
    static int I(JToken row, string key) { var v = row == null ? null : row[key]; return v == null || v.Type == JTokenType.Null ? 0 : (int)v; }
    static int Play(JObject state, string key) { return I(state["play"], key); }
    static string Place(JObject state) { return Gate(Play(state, "d")) + "第 " + Play(state, "s") + " 关"; }

    static string Sorted(JToken rows) { return string.Join(" ", ((JArray)rows).Select(row => row.ToString(Formatting.None)).OrderBy(x => x, StringComparer.Ordinal).ToArray()); }

    // 一局的指纹：关卡、命数、金币、刷新次数、物品和阵容。锁定商品不算
    public static string Sign(JObject state)
    {
        return Play(state, "d") + "/" + Play(state, "s") + "/" + Play(state, "life") + "/" + Play(state, "coin") + "/" + Play(state, "reload") + "|" + Sorted(state["items"]) + "|" + Sorted(state["deck"]);
    }

    JObject Look()
    {
        var state = game.Read();
        place = state["play"] as JObject;
        if (place == null) throw new SoulHalt("读不到魂之盘的进度", 2);
        return state;
    }

    // 记下「这一局现在是自动打的，局面长这样」。下次开始时对得上才算自己的局，对不上（手动玩过）就当成玩家的
    void Remember(JObject state)
    {
        expect = Sign(state);
        var own = Own;
        if (own == null) data["own"] = own = J("at", Stamp(), "d", Play(state, "d"), "wins", 0, "losses", 0);
        own["sig"] = expect;
        own["s"] = Play(state, "s");
        Tag(state);
        game.Save(data);
    }

    // 这一局是替从头重打打的：之后不管从哪个按钮接着打，通关了都算进这一趟
    void Tag(JObject state) { if (Goal == Redo && Play(state, "d") == Want()) Own["trip"] = Trip["at"]; }

    static string Stamp() { return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"); }

    static JObject J(params object[] pairs)
    {
        var o = new JObject();
        for (int i = 0; i + 1 < pairs.Length; i += 2) o[(string)pairs[i]] = pairs[i + 1] == null ? JValue.CreateNull() : JToken.FromObject(pairs[i + 1]);
        return o;
    }

    bool Adopted { get { var own = Own; return own != null && own["adopted"] != null; } }

    // 进行中的这一局能不能接手；不能就停下让玩家选
    void Claim(JObject state)
    {
        if (expect != null) return;                       // 这次开着一直是自动打在操作
        if (mode == "continue" && Sign(state) != choiceSig) mode = "";   // 选完又手动动过：重新问
        var own = Own;
        bool mine = own != null && (string)own["sig"] == Sign(state), off = Off(state);
        if (mine && (!off || mode == "continue")) { expect = Sign(state); Tag(state); return; }
        if (mode == "continue")
        {
            data["own"] = J("at", Stamp(), "d", Play(state, "d"), "wins", 0, "losses", 0, "adopted", true);
            Remember(state);
            return;
        }
        AskPlayer(state);
        if (off) throw new SoulHalt("手里还有一局停在" + Place(state) + (mine ? "（自动打开的）" : "（不是自动打开的，或者中途手动动过）") + "，不是现在要打的" + Gate(Want()) + "，请选「先打完这一局」还是「放弃它」", 1);
        throw new SoulHalt(Place(state) + "有一局不是自动打开的（或者中途手动动过），请选「接着打」还是「放弃重开」", 1);
    }

    void AskPlayer(JObject state)
    {
        Choice = true;
        choiceSig = Sign(state);
        choices = Off(state) ? new[] { "先打完这一局", "放弃它，打" + Gate(Want()) } : new[] { "接着打这一局", "放弃它，重新开" };
    }

    // 玩家哪个都不选：什么也不动，回到能重新点开始的样子
    public void Cancel()
    {
        if (Running || !Choice) return;
        Choice = false;
        Level = 0;
        Say("没有开始，手里那一局没有动");
    }

    public string[] Choices { get { return choices ?? new[] { "接着打这一局", "放弃它，重新开" }; } }

    // 进到魂之盘后定一次这次打什么：选的大关在不在、解锁没有；从头重打是接着上次的进度，还是新开一趟
    void Aim()
    {
        NoteSeason();
        if (aimed) return;
        aimed = true;
        data["session"]["before"] = new JArray(Cleared(data["season"]).OrderBy(d => d).Cast<object>().ToArray());
        if (Goal == "") return;
        string why = GoalBlock(Goal, Group);
        if (why != "") throw new SoulHalt(why, 1);
        if (Goal != Redo) return;
        bool old = !fresh && TripOpen;
        fresh = false;
        if (!old) data["redo"] = J("at", Stamp(), "season", seasonNow, "groups", new JArray(((JArray)data["season"]["groups"]).Select(row => (object)(int)row[0]).ToArray()), "done", new JArray());
        game.Log((old ? "接着上次的从头重打：" : "新开一趟从头重打：") + TripText());
        game.Save(data);
    }

    // ---------- 主流程 ----------
    IEnumerator Main()
    {
        while (true)
        {
            CheckStop();
            yield return Settle();
            string where = game.Where();
            if (where == SoulAutoGame.Outside) { yield return Go(); continue; }
            arrived = true;
            if (where == SoulAutoGame.Broken) throw new SoulHalt("上一场战斗没打完，游戏在问要不要继续：请先在弹窗里选好，再开自动打", 1);
            if (where == SoulAutoGame.Battle) throw new SoulHalt("正在战斗，打完这一场再开自动打", 1);
            if (where == SoulAutoGame.Result) { yield return Leave(""); continue; }
            var state = Look();
            if (I(state["play"], "entered") != 0) throw new SoulHalt("上一场战斗没打完：请先进游戏自己的提示里选好，再开自动打", 1);
            if (where == SoulAutoGame.Lobby) yield return AtLobby(state);
            else yield return AtShop(state);
        }
    }

    // 从别处到魂之盘大厅。只在刚开始时走一次；到不了就停，不重试
    IEnumerator Go()
    {
        string why = game.TravelBlock();
        if (why != "") throw new SoulHalt("没去魂之盘：" + why, 1);
        CheckStop();
        Step = "去魂之盘大厅";
        game.Log(Step);
        game.Travel();
        yield return Until(() => { string where = game.Where(); return where != "" && where != SoulAutoGame.Outside; }, 180f, "去魂之盘 3 分钟还没到大厅，停手", false);
        arrived = true;
        lastOp = game.Now;
    }

    IEnumerator AtLobby(JObject state)
    {
        Aim();
        if (Play(state, "d") > 0)
        {
            if (mode == "giveup" && (giveupSure || Sign(state) == choiceSig))
            {
                mode = ""; giveupSure = false;
                yield return Abandon(state, "玩家选了放弃重开", false);
                yield break;
            }
            if (mode == "giveup") mode = "";              // 选完又手动动过：下面重新问
            Claim(state);
            yield return GoShop("回到" + Place(state), () => game.Resume());
            Remember(Look());
            yield break;
        }
        mode = "";
        if (Own != null)
        {
            if (Own["trip"] != null) game.Log("上次的" + Gate(I(Own, "d")) + "那一局不是在自动打里结束的，不知道结果，不算进从头重打的进度");
            data["own"] = null;
            game.Save(data);
        }
        string why;
        int group = Goal == "" ? game.NextGroup(out why) : NextGoal(out why);
        if (group <= 0) throw new SoulHalt(why, 0);
        if (Done >= Limit) throw new SoulHalt("打完 " + Done + " 局，到上限了，" + (Goal == Pick ? Gate(Group) + "还没通关" : Goal == Redo ? "从头重打还没打完，" + TripText() : "当前赛季还没全部通关"), 1);
        if (Goal != "" && (why = GoalBlock(Pick, group)) != "") throw new SoulHalt(why, 1);
        expect = null; asks = 0; drift = 0; undone = 0;
        int entered = game.Replies("IbDungeonEnterRequest");
        bool again = Goal != "" && Cleared(data["season"]).Contains(group);
        yield return GoShop("开第 " + (Done + 1) + " 局：" + Gate(group) + (again ? "，重新挑战" : "") + "（关卡组 " + group + "）", () => game.Enter(group, again));
        if (game.Replies("IbDungeonEnterRequest") <= entered) throw new SoulHalt("没有真的进到" + Gate(group), 2);
        state = Look();
        if (Play(state, "d") != group) throw new SoulHalt("进的是" + Gate(Play(state, "d")) + "，不是" + Gate(group), 2);
        Remember(state);
    }

    int NextGoal(out string why)
    {
        why = Goal == Pick ? "选定的" + Gate(Group) + "通关了一次，打完了" : "从头重打打完了：" + TripText();
        return Want();
    }

    IEnumerator AtShop(JObject state)
    {
        if (Play(state, "d") <= 0) throw new SoulHalt("商店界面里没有进行中的一局", 2);
        if (!aimed) Aim();
        if (mode == "giveup")
        {
            if (Sign(state) == choiceSig)
            {
                yield return ToLobby("先回大厅再放弃");
                giveupSure = true;                        // 回大厅后金币等数字可能刷新，不再比一次
                yield break;
            }
            mode = "";
        }
        Claim(state);
        if (Sign(state) != expect) throw new SoulHalt("局面和上一步之后不一样了（手动点过？），停手", 1);

        // 问决策
        if (((JArray)state["shop"]).Count == 0) throw new SoulHalt("商店里没读到商品", 2);
        if (++asks > MaxAsks) throw new SoulHalt(Place(state) + "问了 " + MaxAsks + " 次决策还没开打，停下看看", 2);
        Step = "在算下一手";
        Status = Place(state) + "，剩 " + Play(state, "life") + " 命、" + Play(state, "coin") + " 金币";
        JObject answer = null;
        var question = J("v", 1, "play", state["play"], "shop", state["shop"], "items", state["items"], "deck", state["deck"], "canGiveup", !Held(state));
        string lack;
        var own = game.CostumeLevels(out lack);
        if (own != null) question["own"] = own;
        if (!ownNoted) game.Log(own != null ? "服装破度从游戏里读，" + own.Count + " 件" : "没读到服装破度（" + lack + "），决策改用 own.txt 里的旧数据");
        ownNoted = true;
        string id = game.Ask(question);
        yield return Until(() => (answer = game.Answer(id)) != null, 15f, "格鲁菲终端 15 秒没接手决策：确认终端开着，而且是带「自动打」的版本", true);
        yield return Until(() => (answer = game.Answer(id)) != null && (string)answer["state"] == "done", 180f, "决策 3 分钟没算出来", true);
        var plan = answer["result"] as JObject;
        if (plan == null || plan["ok"] == null || !(bool)plan["ok"]) throw new SoulHalt("决策程序没给出操作：" + (plan == null ? "回答是空的" : (string)plan["error"]), 2);
        info = plan["info"];
        NotePolicy((string)plan["name"]);
        foreach (var warn in (plan["warn"] as JArray) ?? new JArray()) game.Log("决策提醒：" + warn);
        var actions = plan["actions"] as JArray;
        if (actions == null || actions.Count == 0) throw new SoulHalt("决策程序给了空的操作", 2);
        game.Log(Status + "；这一手 " + actions.Count + " 步，模拟胜率 " + Percent(info == null ? null : info["win"]));

        var alias = new Dictionary<long, long>();
        foreach (JObject action in actions)
        {
            CheckStop();
            string op = (string)action["op"];
            if (op == "battle") { undone = 0; yield return Fight(state); yield break; }
            if (op == "giveup")
            {
                if (Adopted) { AskPlayer(state); throw new SoulHalt(Place(state) + "算下来放弃重开更快，但这一局是你手动开的，请选「接着打」还是「放弃重开」", 1); }
                if (Off(state)) { AskPlayer(state); throw new SoulHalt(Place(state) + "算下来该放弃了，但这一局不是现在要打的大关，请选「先打完这一局」还是「放弃它」", 1); }
                yield return ToLobby("放弃前先回大厅");
                yield return Abandon(Look(), "决策认为重开更快", true);
                yield break;
            }
            if (op == "sell" && Row(state["deck"], Real((long)action["inven"], alias)) != null)
            {
                // 决策给的顺序有误（同一手里先强化再卖阵上的同一件时会漏掉撤阵）：这一步还没发请求，换成重新算
                string text = Label(op, action) + "时它还摆在阵上（决策给的顺序有误）";
                if (++undone > MaxUndone) throw new SoulHalt(text + "；连续 " + undone + " 手都这样，停手", 2);
                game.Log(text + "：剩下的不照旧计划做，重新读局面再算一次");
                yield break;
            }
            yield return Act(op, action, state, alias);
            var after = Look();
            string wrong = Verify(op, action, state, after, alias);
            if (wrong != "") throw new SoulHalt(wrong, 2);
            Remember(after);
            state = after;
            if (action["coin"] == null || (int)action["coin"] == Play(after, "coin")) continue;
            drift++;
            string off = Label(op, action) + "之后金币是 " + Play(after, "coin") + "，决策预计 " + action["coin"];
            if (drift > MaxDrift) throw new SoulHalt(off + "；这一局第 " + drift + " 次对不上，停手（模拟器的价格规则要核对）", 2);
            game.Log(off + "：剩下的不照旧计划做，重新读局面再算一次");
            yield break;
        }
        undone = 0;
    }

    static string Percent(JToken win) { return win == null ? "—" : ((double)win * 100).ToString("0") + "%"; }

    static string Label(string op, JObject a)
    {
        switch (op)
        {
            case "buy": return "买第 " + ((int)a["slot"] + 1) + " 格（物品 " + a["id"] + "，" + a["price"] + " 金币）";
            case "sell": return "卖 #" + a["inven"] + "（物品 " + a["id"] + "）";
            case "upgrade": return "强化 #" + a["inven"] + "（物品 " + a["id"] + "）到 " + a["level"] + " 级";
            case "deck": return "摆阵容（" + ((JArray)a["deck"]).Count + " 件）";
            case "lock": return ((bool)a["on"] ? "锁定" : "解锁") + "第 " + ((int)a["slot"] + 1) + " 格";
            case "refresh": return "刷新商店（" + a["price"] + " 金币）";
            default: return op;
        }
    }

    static long Real(long inven, Dictionary<long, long> alias)
    {
        long real;
        if (inven >= 0) return inven;
        if (!alias.TryGetValue(inven, out real)) throw new SoulHalt("决策用了没买到的临时编号 " + inven, 2);
        return real;
    }

    static JArray Row(JToken rows, long key) { return (JArray)((JArray)rows).FirstOrDefault(row => (long)row[0] == key); }

    static JArray DeckOf(JObject action, Dictionary<long, long> alias)
    {
        return new JArray(((JArray)action["deck"]).Select(row => new JArray(Real((long)row[0], alias), (int)row[1], (int)row[2])).ToArray());
    }

    // 做一步之前先核对决策说的东西真的在那里，再交给游戏自己的函数
    IEnumerator Act(string op, JObject a, JObject state, Dictionary<long, long> alias)
    {
        if (Sign(Look()) != expect) throw new SoulHalt("局面和上一步之后不一样了（手动点过？），停手", 1);
        int coin = Play(state, "coin");
        string label = Label(op, a);
        const string mismatch = "决策和局面对不上，停手：";
        switch (op)
        {
            case "buy":
            {
                var row = Row(state["shop"], (long)a["slot"]);
                if (row == null || (int)row[2] != (int)a["id"] || (int)row[3] != (int)a["price"] || (int)row[7] != 0) throw new SoulHalt(mismatch + label, 2);
                if (coin < (int)row[3]) throw new SoulHalt("金币不够：" + label, 2);
                yield return Send(label, "IbShopBuyRequest", () => game.Buy((int)a["slot"]));
                break;
            }
            case "sell":
            {
                long inven = Real((long)a["inven"], alias);
                var row = Row(state["items"], inven);
                if (row == null || (int)row[2] != (int)a["id"]) throw new SoulHalt(mismatch + label, 2);
                if (Row(state["deck"], inven) != null) throw new SoulHalt("要卖的还摆在阵上：" + label, 2);
                yield return Send(label, "IbItemSellRequest", () => game.Sell(inven));
                break;
            }
            case "upgrade":
            {
                long inven = Real((long)a["inven"], alias);
                var row = Row(state["items"], inven);
                if (row == null || (int)row[2] != (int)a["id"] || (int)row[3] + 1 != (int)a["level"]) throw new SoulHalt(mismatch + label, 2);
                if (coin < (int)a["price"]) throw new SoulHalt("金币不够：" + label, 2);
                yield return Send(label, "IbItemUpgradeRequest", () => game.Upgrade(inven));
                break;
            }
            case "deck":
            {
                var deck = DeckOf(a, alias);
                foreach (var row in deck)
                    if (Row(state["items"], (long)row[0]) == null || (int)row[1] < 0 || (int)row[1] > 48 || (int)row[2] < 0 || (int)row[2] > 3) throw new SoulHalt(mismatch + "阵容里的 " + row.ToString(Formatting.None), 2);
                if (deck.Select(row => (long)row[0]).Distinct().Count() != deck.Count) throw new SoulHalt(mismatch + "阵容里有重复的物品", 2);
                if (Sorted(deck) == Sorted(state["deck"])) yield break;
                yield return Send(label, "IbDeckSaveRequest", () => game.SaveDeck(deck));
                break;
            }
            case "lock":
            {
                var row = Row(state["shop"], (long)a["slot"]);
                if (row == null || (int)row[2] != (int)a["id"]) throw new SoulHalt(mismatch + label, 2);
                if ((int)row[6] != 0 == (bool)a["on"]) yield break;
                yield return Send(label, "IbShopItemReserveRequest", () => game.Lock((int)a["slot"], (bool)a["on"]));
                break;
            }
            case "refresh":
            {
                if (coin < (int)a["price"]) throw new SoulHalt("金币不够：" + label, 2);
                float gap = game.RefreshGap + 0.3f;
                yield return Until(() => game.Now - lastRefresh >= gap, gap + 30f, "等刷新冷却超时", true);
                lastRefresh = game.Now;
                yield return Send(label, "IbShopRefreshRequest", () => game.Refresh());
                lastRefresh = game.Now;
                break;
            }
            default: throw new SoulHalt("不认识的操作「" + op + "」：终端里的决策程序比助手新，先更新助手", 2);
        }
        game.Redraw();
        yield return Settle();
    }

    // 做完之后看结果对不对；不对就说明原因
    static string Verify(string op, JObject a, JObject before, JObject after, Dictionary<long, long> alias)
    {
        string label = Label(op, a);
        switch (op)
        {
            case "buy":
            {
                var old = new HashSet<long>(((JArray)before["items"]).Select(row => (long)row[0]));
                var fresh = ((JArray)after["items"]).Where(row => !old.Contains((long)row[0])).ToList();
                if (fresh.Count != 1 || (int)fresh[0][2] != (int)a["id"]) return label + "：买完没在背包里找到它";
                alias[(long)a["as"]] = (long)fresh[0][0];
                return "";
            }
            case "sell": return Row(after["items"], Real((long)a["inven"], alias)) == null ? "" : label + "：卖完它还在背包里";
            case "upgrade":
            {
                var row = Row(after["items"], Real((long)a["inven"], alias));
                return row != null && (int)row[3] == (int)a["level"] ? "" : label + "：强化后的等级不对";
            }
            case "deck": return Sorted(DeckOf(a, alias)) == Sorted(after["deck"]) ? "" : label + "：保存后的阵容和要摆的不一样";
            case "lock":
            {
                var row = Row(after["shop"], (long)a["slot"]);
                return row != null && (int)row[6] != 0 == (bool)a["on"] ? "" : label + "：锁定状态没变";
            }
            case "refresh": return Play(after, "reload") == Play(before, "reload") + 1 ? "" : label + "：刷新次数没有加 1";
            default: return "";
        }
    }

    // ---------- 战斗 ----------
    IEnumerator Fight(JObject state)
    {
        if (Sign(Look()) != expect) throw new SoulHalt("局面和上一步之后不一样了（手动点过？），停手", 1);
        yield return Gap(StepGap);
        CheckStop();
        Step = "开战";
        game.Log(Place(state) + " 开战，模拟胜率 " + Percent(info == null ? null : info["win"]));
        int starts = game.Replies("IbStageStartRequest"), ends = game.Replies("IbStageEndRequest");
        game.StartBattle();
        yield return Until(() => game.Replies("IbStageStartRequest") > starts, 90f, "开战 90 秒没有开始", false);
        Step = "战斗中";
        // 这里不会中途丢下：要求停止时也等游戏把这一场打完，只是之后不再操作
        yield return Until(() => game.Replies("IbStageEndRequest") > ends, 600f, "战斗 10 分钟没有结算", false);
        yield return Until(() => game.Where() == SoulAutoGame.Result, 60f, "结算界面 60 秒没有出来", false);
        var end = game.LastEnd();
        bool win = (bool)end["win"], cleared = (bool)end["cleared"];
        int life = (int)end["life"];
        var own = Own;
        own[win ? "wins" : "losses"] = I(own, win ? "wins" : "losses") + 1;
        game.Log(Place(state) + (win ? " 胜" : " 败") + "，剩 " + life + " 命、" + end["coin"] + " 金币");
        asks = 0;
        // 是不是首次通关以服务器说的为准；没说就看开始时记下的通关情况
        bool again = cleared && (end["first"] != null ? !(bool)end["first"] : Ids(data["session"]["before"]).Contains(Play(state, "d")));
        if (cleared || life <= 0) { EndRun(cleared ? "通关" : "命用完", true, again); expect = null; place = J("d", 0); }
        else Remember(Look());
        lastOp = game.Now;
        CheckStop();
        yield return Leave(cleared || life <= 0 ? "exit" : win ? "next" : "retry");
    }

    IEnumerator Leave(string how)
    {
        yield return Gap(2f);
        CheckStop();
        Step = "离开结算界面";
        int shops = game.Replies("IbShopInfoRequest");
        game.LeaveResult(how);
        yield return Until(() =>
        {
            string where = game.Where();
            return how != "next" && how != "retry" && where == SoulAutoGame.Lobby || how != "exit" && where == SoulAutoGame.Shop && game.Replies("IbShopInfoRequest") > shops;
        }, 90f, "离开结算界面 90 秒没有到下一个界面", false);
        yield return Settle();
        lastOp = game.Now;
        if (how == "next" || how == "retry") Remember(Look());
    }

    IEnumerator ToLobby(string what)
    {
        yield return Gap(StepGap);
        CheckStop();
        Step = what;
        game.Log(what);
        game.ToLobby();
        yield return Until(() => game.Where() == SoulAutoGame.Lobby, 60f, what + "：60 秒没回到大厅", false);
        yield return Settle();
        lastOp = game.Now;
    }

    IEnumerator Abandon(JObject state, string why, bool counts)
    {
        yield return Send("放弃" + Place(state) + "（" + why + "）", "IbDungeonGiveUpRequest", () => game.GiveUp());
        if (Own == null) data["own"] = J("at", Stamp(), "d", Play(state, "d"), "s", Play(state, "s"), "wins", 0, "losses", 0);
        EndRun("主动放弃", counts);
        expect = null;
    }

    // 这一局用的打法叫什么（终端随回答给，旧终端没有）：开局写一次日志，中途换了网络就接着记在后面
    void NotePolicy(string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        string before = (string)Own["policy"];
        if (before != null && (before == name || before.EndsWith(" → " + name))) return;
        game.Log((before == null ? "这一局用的打法：" : "打法换成：") + name);
        Own["policy"] = before == null ? name : before + " → " + name;
        game.Save(data);
    }

    void EndRun(string how, bool counts, bool again = false)
    {
        var own = Own;
        var row = J("at", (string)own["at"], "end", Stamp(), "d", I(own, "d"), "s", I(own, "s"), "how", how, "wins", I(own, "wins"), "losses", I(own, "losses"));
        if (own["adopted"] != null) row["adopted"] = true;
        if (own["policy"] != null) row["policy"] = own["policy"];
        if (again) row["again"] = true;
        var runs = (JArray)data["runs"];
        runs.Add(row);
        while (runs.Count > KeepRuns) runs.RemoveAt(0);
        Tally(row, how);
        int d = I(own, "d");
        bool trip = how == "通关" && TripOpen && own["trip"] != null && (string)own["trip"] == (string)Trip["at"] && TripLeft().Contains(d);
        if (trip)
        {
            ((JArray)Trip["done"]).Add(d);
            if (TripLeft().Count == 0) Trip["end"] = Stamp();
        }
        if (how == "通关" && Goal == Pick && d == Group) reached = true;
        data["own"] = null;
        if (counts) Done++;
        game.Save(data);
        game.Log("这一局结束：" + Gate(d) + "，" + (again ? "重新" : "") + how + (how == "通关" ? "" : "在第 " + row["s"] + " 关") + "，" + row["wins"] + " 胜 " + row["losses"] + " 败" + (counts ? "（这次第 " + Done + " 局）" : "") + (row["policy"] == null ? "" : "，打法：" + row["policy"]));
        if (trip) game.Log("从头重打：" + TripText());
    }

    void Tally(JObject row, string how)
    {
        var session = data["session"] as JObject;
        if (session == null) return;
        string id = row["d"].ToString(), key = how == "通关" ? "clear" : how == "命用完" ? "dead" : "giveup";
        var g = session["groups"][id] as JObject;
        if (g == null) session["groups"][id] = g = J("runs", 0, "clear", 0, "dead", 0, "giveup", 0, "best", 0, "wins", 0, "losses", 0);
        g["runs"] = I(g, "runs") + 1;
        g[key] = I(g, key) + 1;
        if (row["again"] != null) g["again"] = I(g, "again") + 1;
        g["best"] = Math.Max(I(g, "best"), I(row, "s"));
        g["wins"] = I(g, "wins") + I(row, "wins");
        g["losses"] = I(g, "losses") + I(row, "losses");
    }

    // 给心跳和界面
    public JObject Beat()
    {
        var runs = (JArray)data["runs"];
        return J("running", Running, "stopping", Stopping, "choice", Choice, "status", Status, "step", Step, "level", Level, "limit", Limit, "done", Done,
            "startedAt", StartedAt == default(DateTime) ? null : (object)StartedAt.ToString("o"), "endedAt", Running || EndedAt == default(DateTime) ? null : (object)EndedAt.ToString("o"),
            "play", place, "win", info == null ? null : info["win"], "policy", info == null ? null : info["policy"],
            "runs", new JArray(runs.Skip(Math.Max(0, runs.Count - 20)).ToArray()), "total", runs.Count,
            "season", seasonNow > 0 && I(data["season"], "id") != seasonNow ? null : data["season"], "session", data["session"], "goal", Goal, "group", Group, "choices", Choice ? Choices : null, "goalText", GoalText(), "redo", data["redo"], "goals", Goals());
    }

    // 指定大关、从头重打现在能不能点：{ redo: 原因, pick: [[大关, 原因]…], trip: 从头重打打到哪了, note: 奖励说明 }，原因空 = 能点
    JObject Goals()
    {
        var season = data["season"] as JObject;
        var rows = season == null ? new JArray() : (JArray)season["groups"];
        return J("note", GoalNote, "trip", TripText(), "redo", GoalBlock(Redo, 0), "pick", new JArray(rows.Select(row => new JArray((int)row[0], GoalBlock(Pick, (int)row[0]))).ToArray()));
    }
}
