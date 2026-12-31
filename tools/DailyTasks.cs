using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Proto.Net;
using Proto.Design.common;
using UnityEngine;

// 一键日常的任务清单：每项都只调用游戏自己的函数（与玩家在界面上点「全部领取」「收获」「扫荡」时游戏调用的相同），
// 由 DailySend 记下游戏实际发出的请求并等服务器回应。混淆名对应客户端 AF311232…（tools/snapshot.ps1 锁定的版本），
// 游戏大更新后要重新核对。各项做法与来源见 docs/planner/auto-daily.md §3。全部未实机验证。
public sealed partial class GearAssistant
{
    const string GClaim = "每日领取", GIdle = "经营收益", GBond = "好感与剧情", GEvent = "活动", GSweep = "扫荡（只用免费行动力 / 门票）", GSettle = "每日结算", GRemain = "今天还剩", GGear = "装备（通行证）", GGearWeek = "装备（周常）";

    static DailyTask NewTask(string id, string group, string name, string desc, Func<DailyTask, IEnumerator> run)
    {
        return new DailyTask { Id = id, Group = group, Name = name, Desc = desc, Run = run };
    }

    // 助手 0.6.0 起清单全部按用户要求做完（auto-daily.md §6 R1–R7、§4 第 2 / 3 批），分两类：
    // - 已实现：0.5.x 做好、在新客户端上至少跑过一次的；
    // - 新做 · 待测试（Untested）：0.6.0 新做或按 R1 / R3 / R6 改过的，还没实机跑过（用户 12-04 下午测）。
    // 默认开 / 关与分类无关（DailyDefaultOffIds）；12-09 起默认开关和默认顺序（DailyDefaultOrder）都照作者当天实际在用的设置，新装的人也是这一套。
    // 顺序按 §6 R1，0.6.4 起活动单独成一段（R8，用户 12-06：先获取一共都有什么活动，再全部领取并做完，防止活动过期）：
    //   ① 不依赖任务的收益 → ② 推进任务进度的动作（咨询、剧情、精炼 / 分解、狩猎、救赎之塔、自动打）
    //   → ③ 活动：活动一览 → 领取（活动扫荡、「领取奖励和代币」= 烟花、商店免费、活动任务）→ 花掉（「领取活动兑换奖励」= 小游戏、兑换：代币领到手再兑）
    //   → ④ 任务类奖励（每日 / 每周 → 成就 → 通行证：任务给通行证经验）→ ⑤ 邮件（通行证等奖励发进邮箱）
    //   → ⑥ 活动收尾（再领一次活动任务、新到的代币再兑、快结束还有剩的标红）→ 今日任务 → 今天还剩
    static readonly string[] DailyUntestedIds = { "myroom", "supporter", "huntdispatch", "level", "counsel", "story", "eventsweep", "roguesweep", "eventmission", "achieve", "pass", "mail", "eventspend", "pvpauto", "colosseumauto", "todayquest", "craftweekly", "trade" };
    // 12-09 用户定：作者当天的 daily-plan.json 开关就是默认。默认关的只有这几项；「狩猎派遣收队」（huntdispatch）同时隐藏，
    // 终端和 F10 都不列，隐藏后拨不了开关，所以必须默认关（计划里手动 on 了才做）
    static readonly string[] DailyDefaultOffIds = { "huntdispatch", "myroom", "story", "todayquest", "colosseumauto", "craftweekly", "trade" };   // craftweekly：实机验证后再默认开
    // 默认顺序（12-09 用户定，= 作者当天 daily-plan.json 的 order；隐藏的「自动打补打」接在「活动收尾」后面，和它在旧默认顺序里的位置一致）。
    // 下面 list.Add 的先后只是按功能分段写，建完清单后按这张表重排；表里没有的项（以后新加的）排在它在 list.Add 里前一项的后面
    static readonly string[] DailyDefaultOrder = {
        "pvpauto", "colosseumauto", "customer", "followers", "guild", "statue", "cafe", "trap", "life", "freegacha",
        "counsel", "supporter", "huntdispatch", "level", "myroom", "story", "dailyrefine", "dailymelt", "craftweekly", "hunt", "roguesweep",
        "eventsweep", "eventmission", "mission", "achieve", "pass", "mail", "eventwrap", "battlewrap", "trade", "todayquest", "eventspend", "remain" };

    List<DailyTask> BuildDailyTasks()
    {
        var list = new List<DailyTask>();
        // ================= ① 不依赖任务的收益 =================
        // 每日结算「内容」行 = 天赋派遣 + 恶魔城 + 末日之书（随从）+ 广场雕像
        list.Add(NewTask("followers", GSettle, "随从奖励（天赋派遣 / 恶魔城 / 末日之书）", "跟着主角、头上有「!」的随从：与在大厅点随从相同，一次领齐到时间的天赋派遣、恶魔城每日奖励、末日之书每日奖励，随从领完离场；派遣是否自动再派按游戏里的「自动派遣」设置", DailyFollowers));
        // 签到奖励发进邮箱，邮件排在最后（公会签到不在每日结算里）
        list.Add(NewTask("guild", GClaim, "公会签到", "与在大厅点「公会」相同：进一次公会，服务器在今天第一次进时自动签到，回应会说是不是刚签上（已签过就记「已做过」）；奖励发进邮箱", DailyGuild));
        list.Add(NewTask("statue", GSettle, "广场雕像", "与游戏「每日结算」领雕像相同：先向服务器查今天能不能领，能领就领（奖励直接进背包，不走邮箱），领完再查一次核对；今天已领过的记「已做过」", DailyStatue));
        // 常客排在餐馆前：领常客互动会推进常客笔记进度，先领常客，餐馆一项才能把新可领的笔记一起领掉
        list.Add(NewTask("customer", GSettle, "格鲁菲餐厅常客（晶石）", "与每日结算「格鲁菲餐厅 · 常客 · 结算」相同：常客互动奖励全部领取（晶石等），没有可领的记「已做过」", DailyCustomer));
        list.Add(NewTask("cafe", GSettle, "餐馆营业额 + 常客笔记", "与每日结算「餐馆营业额现状 · 结算」相同：营业满最短时间就结算累计收益；常客笔记满足条件的奖励一并领（排在常客后面）", DailyCafe));
        list.Add(NewTask("trap", GSettle, "渔笼收获", "与每日结算「渔笼收获情况 · 回收」相同：渔笼累计的鱼和奖励（默认自动卖鱼，终端可改）", DailyTrap));
        list.Add(NewTask("life", GSettle, "助手工作情况", "与每日结算「助手工作情况 · 结算」相同：生活助手累计的奖励", DailyLife));
        list.Add(NewTask("freegacha", GSettle, "每日免费招募（服装 / 装备）", "与每日结算两行招募相同：只用今天的免费次数，绝不花钻石；结果写抽到了什么", DailyFreeGacha));
        list.Add(NewTask("supporter", GClaim, "助战奖励", "别人借用你助战角色给的奖励（与好友界面「助战奖励 · 全部领取」相同）", DailySupporter));
        var huntDispatch = NewTask("huntdispatch", GIdle, "狩猎派遣收队", "已到时间的狩猎派遣收队领奖（不重新派遣，派遣会花行动力）", DailyHuntDispatch);
        huntDispatch.Hidden = true; list.Add(huntDispatch); // 12-09 隐藏、默认关（见 DailyDefaultOffIds）
        list.Add(NewTask("level", GClaim, "账号等级奖励", "升级后还没领的等级奖励", DailyLevel));
        // ================= ② 推进任务进度的动作 =================
        // 每日任务「进入小屋」（助手 0.5.4，tools/DailyMyRoom.cs）：服务器在收到自己小屋数据请求时计数
        list.Add(NewTask("myroom", "每日任务", "进入一次小屋（每日任务）", "与在大厅点「小屋」相同：先发一次进自己小屋时游戏发的请求（不切场景），再刷新任务向服务器核对「进入小屋」任务涨了；没涨就真的进一次小屋场景、3 秒后关掉回大厅（终端选项可关）；今天已经进过的记「已做过」", DailyMyRoom));
        // 快速咨询（R3）：12-09 起默认开；按终端选项 counselMode 自动挑能涨的，或只按终端排好的名单（tools/Friendship.cs）
        list.Add(NewTask("counsel", GBond, "快速咨询", "终端「好感」卡片选「自动」= 只挑还能涨好感、今天没咨询过、已解锁快速咨询的服装，离升级最近的先做；选「按名单」= 只咨询你勾进名单的，按名单顺序。卡在觉醒 / 潜能上限或满级的不碰，结果写角色名和等级变化", DailyCounsel));
        list.Add(NewTask("story", GBond, "每日剧情", "今天还没看的每日剧情", DailyStory));
        // 通行证每天要精炼、分解装备（助手 0.5.2，tools/DailyGear.cs）；清单来自终端养成页同步的 gear-ops.json
        list.Add(NewTask("dailyrefine", GGear, "每日精炼（通行证）", "每天精炼一件：先挑养成页「有用」清单里还没精炼到目标（≤ 18 分）的，专武优先；都到位了就挑任意一件专武只精炼 1 次（连续精炼 目标 24、次数 1，精炼不会掉分），没有专武再挑别的满级装备。同一天做过就跳过", DailyRefine));
        list.Add(NewTask("dailymelt", GGear, "每日分解（通行证）", "养成页分解清单（规划器判定没用的）先强化到分解档位再分解；游戏锁 / 本地锁 / 穿戴中 / 末日之书穿戴 / 保护名单的绝不分解。今天免费招募刚抽到的装备：先让采集器马上出快照、等终端按新快照重新同步清单（最多 90 秒）再一起分；终端没开就只分清单里已有的", DailyMelt));
        // 每周任务「制作装备」（trade-daily-plan.md §2.2 D5，tools/DailyCraft.cs）：调游戏装备制作界面自己的「制作」按钮，只花材料和游戏制作本来要的天赋神药
        var craftWeekly = NewTask("craftweekly", GGearWeek, "周常制作装备", "本周任务里有「制作装备」（条件 20：做某品阶装备 N 件）或「进入制作界面」（条件 44）且还没完成时才做：与背包里点「装备制作」相同打开制作界面（条件 44 开一次就关）；条件 20 在品阶符合、天赋已解锁、材料够的配方里挑每件材料总数最少的，调游戏界面自己的「制作」按钮做差的件数（一般 1 件），每做完一个任务就刷新任务核对进度涨了，最后关掉制作界面。只花材料和游戏制作本来要的天赋神药（免费资源），不花钻石 / 付费货币；材料不够、背包满、天赋等级不够时不做，结果写清原因；本周已完成的记「已做过」；本周已经为某个任务做够了件数、进度却没涨的不再重复做。默认关，实机验证过再打开", DailyCraftWeekly);
        craftWeekly.Spends = true; list.Add(craftWeekly);
        var hunt = NewTask("hunt", GSettle, "狩猎（狩猎场 / 冒险航线：哥布林遗迹 · 史莱姆王国 · 圣石洞穴）", "与每日结算狩猎四行相同（后三行就是冒险航线 / 天空之路，用扫荡打，不进野外地图）、地点用游戏每行默认选的那一关：火把全给圣石洞穴；米饭全给带「+100%」加成的行（几行都有就平分），都没加成时给狩猎场", DailySettleHunt);
        hunt.Spends = true; list.Add(hunt);
        // 扫荡：只用游戏界面上有「扫荡」按钮的玩法，只花免费行动力 / 免费门票（12-09 起两项都默认开）
        var sweep = NewTask("roguesweep", GSweep, "救赎之塔扫荡", "免费门票全部扫在能快速通关的最高层（与大厅的「快速通关」相同；正在一局里时不扫）", DailyRogueSweep);
        sweep.Spends = true; list.Add(sweep);
        // 自动打（R7，助手 0.6.0，tools/DailyBattle.cs）：游戏自带的「后台自动战斗」（自动战斗弹窗里开「后台」后点确定的同一个函数），
        // 不进战斗场景、没有结算窗口；只用免费票，付费票一少立刻取消；终端选项（0.6.3 起两边分开）：
        // pvpMode / colosseumMode：0 = 只打够今天任务要的场数，1 = 免费票全打完（12-09 起默认，没设过时看旧键 autoBattleMode），2 = 自定义场数 pvpCount / colosseumCount；
        // pvpBoost：镜中之战每场消耗几倍门票（游戏弹窗「加速」，12-09 起默认 20，超过上限按上限；0 = 跟游戏弹窗上次设的一样）
        var pvp = NewTask("pvpauto", GSettle, "镜中之战自动打", "用游戏自带的后台自动战斗打镜中之战，只用免费票；服务器接受后转到后台打，一键日常接着做别的项（领任务 / 成就 / 通行证奖励前等它打完，一轮做完还没打完的打完自动记结果）；场数（任务要的 / 免费票打完 / 自定义）和每场消耗几倍门票（游戏的「加速」）在终端「选项」里设，默认免费票全部打完、每场 20 倍（超过游戏上限按上限）；剩的票不够这个倍率一场时降倍率再打一场；选「免费票全部打完」时，领完任务 / 通行证 / 邮件后新到的免费票在邮件后面再补打；输赢不管，一轮最多 40 场，付费票 / 钻石一少、免费票多扣就取消并醒目提醒", DailyPvpAuto);
        pvp.Spends = true; list.Add(pvp);
        var colosseum = NewTask("colosseumauto", GSettle, "黄金竞技场自动打", "默认关。同上，打黄金竞技场（同样转到后台，可以和镜中之战同时打）：只用免费票，场数在终端「选项」里设（竞技场没有加速）；本赛季不限次数时「免费票打完」按任务场数算；输赢不管，一轮最多 100 场", DailyColosseumAuto);
        colosseum.Spends = true; list.Add(colosseum);
        // ================= ③ 活动：先列出全部开放中的活动，再领取，最后花掉（助手 0.6.4，tools/DailyEvents.cs） =================
        // 0.6.3 前兑换排在活动任务前面，兑换时活动任务给的代币还没领（12-06 实机：3.5 周年兑换所硬币持有 0，一个没换）
        sweep = NewTask("eventsweep", GSweep, "活动关卡扫荡", "免费活动 AP 全部扫在最新活动里已三星、允许扫荡的最难一关（与活动关卡的「扫荡」按钮相同）；排在活动任务前，扫荡算任务进度、掉的代币一起兑", DailyEventSweep);
        sweep.Spends = true; list.Add(sweep);
        // 活动任务排在小游戏和兑换前：任务奖励里有兑换代币、小游戏道具（骰子等）
        // 领取奖励和代币（0.6.12）：原「烟花活动」「活动商店免费商品」「活动任务」合成一项，依次做；没有烟花活动、商店没有免费商品的那段不显示
        list.Add(NewTask("eventmission", GEvent, "领取奖励和代币", "依次：活动一览（列出开放中的活动、3 天内结束的排前，只读）→ 今天的烟花奖励（开着烟花活动才有）→ 活动商店里标价 0、还有剩余次数的免费商品（不花货币；真钱 / 钻石标价的永远不碰）→ 开放中的活动任务（含 Pickup / 助力任务）：每个页签「全部领取」，先领快结束的；领到的代币和道具排在兑换前面接着用；已结束的活动整个跳过；邮件后面的「活动收尾」（补领、补兑、重新列一遍）也归这一项，这一项关着它也不做", DailyEventClaim));
        // 需要兑换（0.6.11）：原「活动小游戏」「活动兑换（箱子）」合成一项。兑换默认开；小游戏看选项 eventSpendGames（花背包里的活动道具，12-09 起默认开），玩完再兑
        var spend = NewTask("eventspend", GEvent, "领取活动兑换奖励", "排在活动任务后面（任务给的代币领到手再兑）：用活动代币把开放中活动的兑换箱一页页兑完（与兑换界面「最大」相同，兑空自动翻页），快结束的先兑；活动商店里同一种代币还要买的限购商品先留够，活动最后一天（商店也不比它晚结束）不再留；不花钻石或付费道具。选项里打开「也玩活动小游戏」后，先玩开放中的骰子盘、宾果、拼图等（花背包里的活动道具，默认开），再兑", DailyEventSpend);
        spend.Spends = true; list.Add(spend);
        // ================= ④ 任务类奖励：刚做完的任务一起结算 =================
        list.Add(NewTask("mission", GSettle, "每日 / 每周任务", "与每日结算「任务」行相同：每日、每周两页各「全部领取」，再领进度奖励", DailyMission));
        list.Add(NewTask("achieve", GClaim, "成就 / 称号奖励", "成就、称号两页各「全部领取」", DailyAchieve));
        // 通行证排在任务后面：每日 / 每周 / 活动任务给通行证经验
        list.Add(NewTask("pass", GClaim, "通行证奖励", "开放中的通行证（含活动通行证）：基础奖励全部领；买了高级的再领高级（排在任务后面，任务给的通行证经验一起算）", DailyPass));
        // ================= ⑤ 邮件：签到、通行证等奖励都发进邮箱 =================
        list.Add(NewTask("mail", GClaim, "邮件全部领取", "排在任务奖励后面（公会签到、通行证等奖励刚发进邮箱）：普通邮箱，与游戏「全部领取」相同每 10 封一批；付费商品邮箱不碰", DailyMail));
        // ================= ⑥ 活动收尾（助手 0.6.4，tools/DailyEvents.cs） =================
        // 活动收尾（0.6.12）：并入「领取奖励和代币」，但仍排在邮件后面跑一遍，所以是隐藏项，开关跟着「领取奖励和代币」（FollowHiddenTasks）
        var wrap = NewTask("eventwrap", GEvent, "活动收尾（并入「领取奖励和代币」）", "排在邮件后面：再领一次活动任务（兑换 / 小游戏刚做完的），邮件或任务里新到的代币再兑一次（「活动任务」「活动兑换」关着的不做）；最后重新列一遍活动，3 天内结束、还有奖励没领 / 代币没换 / 道具没玩的标红提醒", DailyEventWrap);
        wrap.Hidden = true; list.Add(wrap);
        // 自动打补打（tools/DailyBattle.cs）：自动打排在任务奖励前面，任务 / 通行证 / 邮件发来的免费票在这里补打（只在「免费票全部打完」时）。
        // 隐藏项，开关跟着「镜中之战自动打」「黄金竞技场自动打」（FollowHiddenTasks），结果并进主项那一行
        var battleWrap = NewTask("battlewrap", GSettle, "自动打补打（领奖后新到的免费票）", "排在邮件和活动收尾后面：镜中之战 / 黄金竞技场选了「免费票全部打完」、这轮已经自动打过的，领完任务、通行证、邮件后又有免费票就再打一轮（同样只用免费票、同样的保护）", DailyBattleWrap);
        battleWrap.Hidden = true; battleWrap.Spends = true; list.Add(battleWrap);
        // ---- 最后：列出今天还没做的 ----
        // 今日任务：游戏没有今日任务的快速通关（IsQuickPlay 是主线 / 支线剧情的），只读状态（tools/DailyEventPlay.cs）
        // 跑商（助手 0.1.21，tools/TradeRunner.cs）：按终端跑商页的设置跑一轮，排在领奖、邮件后面（任务 / 邮件发来的食材也一起算）
        var trade = NewTask("trade", "跑商", "跑商（测试中）", "按终端跑商页的设置跑一轮：砍价 + 买东西（助手按利润挑货、接管收藏一次买完，天赋神药不够先买）→ 吸收（终端挑的卡带）→ 料理（成品今天是出售日、卖价高于买素材的钱，缺素材先买）→ 出售（今天是出售日的，扣保留量）→ 偷窃（本周没偷过的 NPC）→ 循环砍价。只调游戏界面自己的按钮；钻石和抽卡相关的不碰，天赋神药 / 金币可设保留下限（默认不限）；做完回奇幻广场。默认关，实机验证过再打开", DailyTrade);
        trade.Hidden = !TradeEnabled; trade.Spends = true; list.Add(trade);
        list.Add(NewTask("todayquest", GRemain, "今日任务（只看状态）", "游戏没有今日任务的快速通关，只能在任务板接了去做：这里只查还能接几个、进行中几个（与打开任务板时发的查询相同），不改任何进度", DailyTodayQuest));
        list.Add(NewTask("remain", GRemain, "今天还剩", "最后再查一遍：每日结算里还剩的行、游戏「内容捷径」页里今天还能打的玩法、没完成的每日 / 每周任务、剩下的免费票和行动力；只列出来，不自动打", DailyRemain));
        foreach (var task in list)
        {
            task.Ready = true;
            task.Untested = Array.IndexOf(DailyUntestedIds, task.Id) >= 0;
            task.DefaultOn = Array.IndexOf(DailyDefaultOffIds, task.Id) < 0;
            task.Enabled = task.DefaultOn;
        }
        // 按 DailyDefaultOrder 重排（与 DailyOrderRank 同一规则：表里没有的接在 list.Add 里前一项后面）
        string[] built = list.Select(task => task.Id).ToArray();
        list = list.OrderBy(task => DailyOrderRank(task.Id, DailyDefaultOrder.ToList(), built)).ToList();
        // 默认顺序（终端「恢复默认顺序」或 daily-plan.json 没有 order 时用）
        dailyDefaultIds = list.Select(task => task.Id).ToArray();
        // 制作装备（DailyCraft.cs）：路径、反射、提示旁观补丁、锻造清单读取和状态轮询都在这里初始化一次（InitDaily 里调本函数时路径已设好）
        InitCraft();
        return list;
    }

    // 记一份结果：done 计数 + 结果文字
    static void Got(DailyTask t, string what)
    {
        t.Done++;
        t.Result = t.Result == "" || t.Done == 1 ? what : t.Result + "；" + what;
    }

    // ================= 每日领取 =================

    IEnumerator DailyMail(DailyTask t)
    {
        ὦὬὦὢὠὬὧὠὧὨὫ.ὪὧὮὦὣὧὬὥὮὤὭ();
        yield return DailySend(t, "刷新邮箱", () => ὦὬὦὢὠὬὧὠὧὨὫ.ὡὦὮὪὮὨὦὫὯὩὨ(0L, 100, null, false));
        if (!DailyOk()) yield break;
        int mails = 0, refetch = 0;
        for (int round = 0; round < 40 && !dailyStopAsked; round++)
        {
            var cache = ὦὬὦὢὠὬὧὠὧὨὫ.ὤὪὩὩὪὬὩὫὩὣὤ;
            if (cache == null || cache.Count == 0)
            {
                // 与游戏一样：一页领完再拉一次，超过 100 封时还有下一页
                if (mails == 0 || refetch >= 5) break;
                refetch++;
                yield return DailySend(t, "再拉一页邮件", () => ὦὬὦὢὠὬὧὠὧὨὫ.ὡὦὮὪὮὨὦὫὯὩὨ(0L, 100, null, false));
                if (!DailyOk()) break;
                cache = ὦὬὦὢὠὬὧὠὧὨὫ.ὤὪὩὩὪὬὩὫὩὣὤ;
                if (cache == null || cache.Count == 0) break;
            }
            var batch = cache.Count > 10 ? cache.GetRange(0, 10) : new List<MailDBInfo>(cache);
            int before = cache.Count;
            yield return DailySend(t, "领取 " + batch.Count + " 封邮件", () => ὦὬὦὢὠὬὧὠὧὨὫ.ὡὭὯὯὬὦὥὫὡὫὫ(MailUI.ὬὨὠὯὩὩὥὭὨὢὬ.Normal, batch, null));
            if (!DailyOk()) break;
            mails += batch.Count;
            if (ὦὬὦὢὠὬὧὠὧὨὫ.ὤὪὩὩὪὬὩὫὩὣὤ.Count >= before) break; // 缓存没变少：不再重复发
        }
        ὦὬὦὢὠὬὧὠὧὨὫ.ὪὧὮὦὣὧὬὥὮὤὭ(); // 游戏攒着准备弹窗的奖励清单，不弹窗直接清掉
        if (mails > 0) { t.Done = mails; t.Result = "领了 " + mails + " 封"; }
        else if (t.State == "run") t.Result = "没有可领的邮件";
    }

    static string MissionSummaryText(ὡὮὩὯὩὦὭὮὤὫὭ.ὤὮὫὠὮὪὦὥὪὫὬ info)
    {
        return "每日 " + info.ὢὯὥὫὫὥὩὦὤὢὩ.ὩὡὣὧὠὧὯὩὯὯὤ + "/" + info.ὢὯὥὫὫὥὩὦὤὢὩ.ὫὫὥὮὪὧὣὤὬὠὧ +
            "（进度 " + info.ὨὯὦὨὫὪὬὩὪὠὪ.ὩὡὣὧὠὧὯὩὯὯὤ + "/" + info.ὨὯὦὨὫὪὬὩὪὠὪ.ὫὫὥὮὪὧὣὤὬὠὧ +
            "），每周 " + info.ὦὢὩὥὣὡὡὧὫὡὣ.ὩὡὣὧὠὧὯὩὯὯὤ + "/" + info.ὦὢὩὥὣὡὡὧὫὡὣ.ὫὫὥὮὪὧὣὤὬὠὧ +
            "（进度 " + info.ὢὦὪὠὧὡὥὭὨὢὯ.ὩὡὣὧὠὧὯὩὯὯὤ + "/" + info.ὢὦὪὠὧὡὥὭὨὢὯ.ὫὫὥὮὪὧὣὤὬὠὧ + "）";
    }

    // 每日 / 每周任务：先调 ὧὮὢὬὢὫὫὠὭὮὤ.ὮὠὢὠὨὣὩὫὣὪὩ(true, null, false) 刷新任务数据（MissionInfoRequest），
    // 再用每日结算同款判断 ὡὮὩὯὩὦὭὮὤὫὭ.ὤὫὧὥὢὭὥὬὦὬὣ()（其 .ὡὨὩὧὣὠὥὠὯὫὭ 即 ὬὧὤὠὠὩὣὣὤὪὠ()）区分 Complete / Disable / Able。
    // 领取与 DailySettlementUI.ὠὡὯὡὥὦὩὤὬὣὬ / ὩὯὧὫὧὭὬὪὥὠὨ（DailySettlementUI.cs:423-447, 1681-1698, 1877-1890）完全相同：
    // 先 MG_DAILY 后 MG_WEEKLY，各调 ὯὠὪὧὮὨὫὮὠὠὯ(0, 0, (int)类型, 0L, true, 0, 回调, true, false)（第 8 参 showPopup=true、第 9 参 showLoading=false），
    // 若 ὫὦὯὢὨὣὣὫὪὬὤ(类型) 再调 ὮὮὦὬὨὯὪὧὭὢὫ((int)类型, 0, true, 回调)；完成后调 ὢὮὮὠὬὦὡὣὯὯὥ.ὣὨὥὫὦὢὠὯὮὮὩ() 刷新任务红点缓存
    // （MenuUI.UpdateMissionPassIssue() 是界面刷新，不调）。领完再刷新一次向服务器核对。
    IEnumerator DailyMission(DailyTask t)
    {
        yield return DailySend(t, "刷新任务", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὮὠὢὠὨὣὩὫὣὪὩ(true, null, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发刷新任务请求，任务状态未知"; yield break; }
        if (!DailyOk()) yield break;

        var before = ὡὮὩὯὩὦὭὮὤὫὭ.ὤὫὧὥὢὭὥὬὦὬὣ();
        var state = before.ὡὨὩὧὣὠὥὠὯὫὭ;
        DailyLog(t.Name + "：领之前——" + (state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Able ? "有可领奖励"
            : state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Complete ? "全部已领完" : "暂无可领奖励") + "（" + MissionSummaryText(before) + "）");
        if (state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Complete)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：今天能领的任务奖励都领过了";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }
        if (state != ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Able)
        {
            t.Result = "当前没有可领的任务奖励（" + MissionSummaryText(before) + "）";
            yield break;
        }

        var allRewards = new List<ὩὦὤὩὪὣὩὤὫὩὡ>();
        bool claimedAny = false;
        foreach (var tab in new[] { ὦὥὬὧὦὠὢὨὩὧὣ.MG_DAILY, ὦὥὬὧὦὠὢὨὩὧὣ.MG_WEEKLY })
        {
            if (dailyStopAsked) break;
            string label = tab == ὦὥὬὧὦὠὢὨὩὧὣ.MG_DAILY ? "每日" : "每周";
            int type = (int)tab;
            yield return DailySend(t, label + "任务全部领取", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὯὠὪὧὮὨὫὮὠὠὯ(0, 0, type, 0L, true, 0, rewards =>
            {
                try { if (rewards != null) allRewards.AddRange(rewards); }
                catch { }
            }, true, false), true);
            if (DailyOk()) claimedAny = true;
            if (!dailyStopAsked && ὧὮὢὬὢὫὫὠὭὮὤ.ὫὦὯὢὨὣὣὫὪὬὤ(tab))
            {
                yield return DailySend(t, label + "进度奖励", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὮὮὦὬὨὯὪὧὭὢὫ(type, 0, true, list =>
                {
                    try { if (list != null) allRewards.AddRange(list); }
                    catch { }
                }), true);
                if (DailyOk()) claimedAny = true;
            }
        }
        // 对应 DailySettlementUI.cs:418, 1684, 1886：刷新任务红点缓存；MenuUI.UpdateMissionPassIssue() 为界面刷新，不调
        try { ὢὮὮὠὬὦὡὣὯὯὥ.ὣὨὥὫὦὢὠὯὮὮὩ(); }
        catch { }

        if (dailyStopAsked && !claimedAny) yield break;

        string rewardText = SettleShort(SettleRewardText(allRewards), 100);
        DailyLog(t.Name + "：领奖回应：" + (rewardText != "" ? rewardText : (claimedAny ? "回应里没有道具" : "没有请求成功")));

        yield return DailySend(t, "向服务器核对", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὮὠὢὠὨὣὩὫὣὪὩ(true, null, false), true);
        bool verified = DailyOk();
        var after = ὡὮὩὯὩὦὭὮὤὫὭ.ὤὫὧὥὢὭὥὬὦὬὣ();
        bool stillAble = verified && after.ὡὨὩὧὣὠὥὠὯὫὭ == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Able;
        DailyLog(t.Name + "：领之后——" + (!verified ? "核对没成功" : stillAble ? "服务器仍说有可领奖励" : "没有待领奖励了") + "（" + MissionSummaryText(after) + "）");
        if (stillAble)
        {
            t.State = "fail";
            t.Result = "领奖回应成功，但服务器仍说还有可领的任务奖励（看 daily.log）";
            yield break;
        }
        if (claimedAny || allRewards.Count > 0)
            Got(t, "领了：" + (rewardText != "" ? rewardText : "回应里没有道具") + (verified ? "" : "；核对请求没成功，以领奖回应为准"));
        else
        {
            t.State = "fail";
            t.Result = "任务领奖请求都失败了（看 daily.log）";
        }
    }

    IEnumerator DailyPass(DailyTask t)
    {
        yield return DailySend(t, "刷新通行证", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὭὧὤὬὠὥὬὧὬὫὣ());
        if (dailySent && !DailyOk()) yield break;
        if (!ὧὮὢὬὢὫὫὠὭὮὤ.ὬὩὮὫὦὯὫὣὯὯὣ()) { t.Result = "没有可领的通行证奖励"; yield break; }
        var user = ὡὦὥὮὣὦὦὢὥὠὣ.ὮὨὤὩὫὩὨὤὡὥὮ;
        var passes = (ὦὭὭὯὫὬὠὣὡὣὫ.ὦὣὭὨὥὢὣὩὢὯὩ() ?? new List<PassTable>())
            .Where(p => p.NewbiePassStep <= user.NewbiePassStep && (p.PassType != 2 || ὡὦὥὮὣὦὦὢὥὠὣ.ὣὤὣὮὬὦὭὣὫὫὫ(Define_ContentOpenType.ContentUnlockMyRoom, 1)))
            .Select(p => p.Id).Distinct().ToList();
        foreach (int id in passes)
        {
            if (!ὧὮὢὬὢὫὫὠὭὮὤ.ὩὬὥὩὭὦὫὨὡὩὮ(id)) continue;
            int passId = id;
            yield return DailySend(t, "通行证 " + passId + " 基础奖励", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὣὨὦὠὨὤὨὤὭὦὪ(passId, 0, Define_PassRewardType.SprBasic, true, null), true);
            if (DailyOk()) Got(t, "通行证基础");
            if (ὧὮὢὬὢὫὫὠὭὮὤ.ὤὦὯὯὧὣὤὫὡὢὣ(passId))
            {
                yield return DailySend(t, "通行证 " + passId + " 高级奖励", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὣὨὦὠὨὤὨὤὭὦὪ(passId, 0, Define_PassRewardType.SprPremium1, true, null), true);
                if (DailyOk()) Got(t, "通行证高级");
            }
        }
    }

    IEnumerator DailyAchieve(DailyTask t)
    {
        yield return DailySend(t, "刷新成就", () => ὠὪὢὪὪὪὫὬὩὬὨ.ὤὮὮὣὦὧὤὡὪὦὧ(false, null));
        if (dailySent && !DailyOk()) yield break;
        for (int group = 0; group <= 1; group++)
        {
            var ready = ὠὪὢὪὪὪὫὬὩὬὨ.ὦὢὦὢὬὡὣὧὠὫὨ(group);
            if (ready == null || ready.Count == 0) continue;
            int contents = group;
            string label = group == 0 ? "成就" : "称号";
            yield return DailySend(t, label + "全部领取（" + ready.Count + " 个）", () => ὠὪὢὪὪὪὫὬὩὬὨ.ὭὤὬὢὧὯὩὩὬὦὪ(ready, contents, null), true);
            if (DailyOk()) Got(t, label + " " + ready.Count + " 个");
        }
    }

    IEnumerator DailyLevel(DailyTask t)
    {
        var user = ὡὦὥὮὣὦὦὢὥὠὣ.ὮὨὤὩὫὩὨὤὡὥὮ;
        var levels = new List<int>();
        for (int i = user.LevelReward + 1; i <= user.UserExpToLevel; i++) levels.Add(i);
        if (levels.Count == 0) { t.Result = "没有没领的等级奖励"; yield break; }
        yield return DailySend(t, "等级奖励 " + levels.Count + " 级", () => ὬὦὬὥὥὫὪὥὧὫὣ.ὮὫὮὮὠὪὤὯὩὧὣ(levels), true);
        if (DailyOk()) Got(t, "领了 " + levels.Count + " 级的奖励");
    }

    IEnumerator DailySupporter(DailyTask t)
    {
        var usage = ὨὩὠὣὨὥὦὣὫὠὨ.ὪὪὥὦὥὮὠὠὦὮὠ;
        var ids = usage == null ? new List<long>() : usage.Where(u => !u.RewardReceived).Select(u => u.Id).ToList();
        if (ids.Count == 0) { t.Result = "没有没领的助战奖励"; yield break; }
        yield return DailySend(t, "助战奖励 " + ids.Count + " 份", () => ὨὩὠὣὨὥὦὣὫὠὨ.ὣὥὪὭὬὯὫὦὫὡὣ(ids, null), true);
        if (DailyOk()) Got(t, "领了 " + ids.Count + " 份");
    }

    // 从雕像领奖回应的 RewardDBInfoBundle 拼可读奖励清单；出错返回已拼好的部分或空串
    static string StatueRewardText(RewardDBInfoBundle bundle)
    {
        if (bundle == null) return "";
        var parts = new List<string>();
        try
        {
            if (bundle.ItemInfo != null && bundle.ItemInfo.Count > 0)
            {
                var order = new List<string>();
                var counts = new Dictionary<string, int>();
                var names = new Dictionary<string, string>();
                foreach (var item in bundle.ItemInfo)
                {
                    if (item == null) continue;
                    string key = item.Type + ":" + item.Id;
                    if (!counts.ContainsKey(key))
                    {
                        order.Add(key);
                        counts[key] = 0;
                        string name = AccountSnapshot.ItemName(item.Type, item.Id);
                        names[key] = !string.IsNullOrEmpty(name) ? name : "道具 " + item.Type + "-" + item.Id;
                    }
                    counts[key] += item.Count;
                }
                foreach (string key in order)
                    parts.Add(names[key] + "×" + counts[key]);
            }
            if (bundle.CharInfo != null && bundle.CharInfo.Count > 0) parts.Add("角色 " + bundle.CharInfo.Count + " 个");
            if (bundle.CostumeInfo != null && bundle.CostumeInfo.Count > 0) parts.Add("服装 " + bundle.CostumeInfo.Count + " 套");
            if (bundle.EquipInfo != null && bundle.EquipInfo.Count > 0) parts.Add("装备 " + bundle.EquipInfo.Count + " 件");
        }
        catch { }
        return string.Join("、", parts.ToArray());
    }

    // 广场雕像每日奖励：查状态调用 ὭὣὯὧὩὪὡὭὬὮὫ.ὥὨὩὨὠὤὣὨὠὬὩ(false, null)（发 SquareRewardInfoRequest，
    // 回应 SquareRewardInfoResponse.IsObtainableDailyReward 会由游戏写入静态属性 ὦὡὣὯὤὤὪὤὭὮὪ；不要传 silent=true，
    // 那条路的回调只在登录批量收包时触发，平时发出去没人处理）。领前用每日结算同款判断 ὡὮὩὯὩὦὭὮὤὫὭ.ὪὡὨὫὣὢὢὢὨὨὮ()
    // 区分未解锁 / 已领 / 可领。领奖发 SquareRewardRequest，参数 (null, null, true, false) 与游戏「每日结算」领雕像时完全相同：
    // isDailySettlement=true 时回应处理不碰 GameFieldManager 上的主角播动画，避免切场景主角为空时在游戏回应处理里抛异常导致断线。
    // 奖励在回应的 RewardInfoBundle 里、由游戏直接写进背包，不走邮箱；大厅雕像的头顶图标每帧按那个静态标志自己刷新。
    IEnumerator DailyStatue(DailyTask t)
    {
        yield return DailySend(t, "查今天能不能领", () => ὭὣὯὧὩὪὡὭὬὮὫ.ὥὨὩὨὠὤὣὨὠὬὩ(false, null));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发查询请求，雕像状态未知"; yield break; }
        if (!DailyOk()) yield break;

        var state = ὡὮὩὯὩὦὭὮὤὫὭ.ὪὡὨὫὣὢὢὢὨὨὮ();
        DailyLog(t.Name + "：领之前——服务器说" + (state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Able ? "今天可领"
            : state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Complete ? "已领" : "玩法未解锁"));
        if (state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Disable) { t.Result = "广场雕像还没解锁"; yield break; }
        if (state == ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Complete)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：服务器说今天已领";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }
        if (state != ὡὮὩὯὩὦὭὮὤὫὭ.ὬὤὦὠὤὯὩὩὣὯὫ.Able) { t.Result = "广场雕像还没解锁"; yield break; }

        yield return DailySend(t, "领雕像奖励", () => ὭὣὯὧὩὪὡὭὬὮὫ.ὫὨὫὧὦὥὠὠὬὫὧ(null, null, true, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发领奖请求"; yield break; }
        if (!DailyOk()) yield break;

        string rewardText = "";
        try
        {
            var reply = SquareRewardResponse.Parser.ParseFrom(dailyReply.Data);
            rewardText = StatueRewardText(reply != null ? reply.RewardInfoBundle : null);
        }
        catch { rewardText = "回应读不懂"; }
        DailyLog(t.Name + "：领奖回应：" + (rewardText != "" ? rewardText : "回应里没有道具"));

        yield return DailySend(t, "向服务器核对", () => ὭὣὯὧὩὪὡὭὬὮὫ.ὥὨὩὨὠὤὣὨὠὬὩ(false, null), true);
        bool verified = DailyOk();
        if (verified && ὭὣὯὧὩὪὡὭὬὮὫ.ὦὡὣὯὤὤὪὤὭὮὪ)
        {
            DailyLog(t.Name + "：领之后——服务器说仍可领");
            t.State = "fail";
            t.Result = "领奖回应成功，但服务器仍说今天可领（看 daily.log）";
            yield break;
        }
        DailyLog(t.Name + "：领之后——" + (verified ? "服务器说今天已领" : "核对没成功"));
        Got(t, "领了：" + (rewardText != "" ? rewardText : "回应里没有道具") + (verified ? "；服务器确认今天已领" : "；核对请求没成功，以领奖回应为准"));
    }

    // ---- 随从奖励 ----
    // 大厅里跟着主角走、头上有「!」的随从 = 到时间的天赋派遣（FieldDispatchObjectController）、恶魔城每日奖励、末日之书每日奖励。
    // 玩家点任意一个随从，游戏调用 ὪὡὬὦὥὪὠὭὦὭὧ.ὬὬὤὯὥὢὠὨὠὬὩ：三样一起领（DispatchReward + TotalWarReward + EvilCastleDailyReward），
    // 合并成一次奖励弹窗、随从离场，再按「自动派遣」设置（PlayerPrefs AutoDispatch，默认开）用催化剂重新派遣。
    // 0.4.0 是分开调三个领奖函数：服务器那边领到了，但恶魔城回调传了空，随从留在场上「!」不消失。
    // 现在先调同一个函数，领完按缓存对账，没领到的再逐个补领（补领恶魔城时带上与游戏相同的离场回调）。
    static List<DispatchDBInfo> DispatchCache()
    {
        return ὡὦὥὮὣὦὦὢὥὠὣ.ὧὩὭὩὦὯὪὫὫὢὪ ?? new List<DispatchDBInfo>();
    }

    static List<int> ReadyDispatchIds()
    {
        long now = ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.UnixTimeStamp();
        return DispatchCache().Where(d => d != null && d.Id != 0 && d.EndTime <= now).Select(d => d.Id).ToList();
    }

    static int WorkingDispatchCount()
    {
        long now = ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.UnixTimeStamp();
        return DispatchCache().Count(d => d != null && d.Id != 0 && d.EndTime > now);
    }

    // 「派遣中 6 队，下一队 18:20 到」；没有派遣中的返回空串。EndTime 是 Unix 时间（游戏里按毫秒比较，按数值大小兼容秒）
    static string NextDispatchText()
    {
        long now = ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.UnixTimeStamp();
        var working = DispatchCache().Where(d => d != null && d.Id != 0 && d.EndTime > now).Select(d => d.EndTime).ToList();
        if (working.Count == 0) return "";
        long next = working.Min();
        var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime at = (next > 100000000000L ? epoch.AddMilliseconds(next) : epoch.AddSeconds(next)).ToLocalTime();
        return "派遣中 " + working.Count + " 队，下一队 " + at.ToString(at.Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm") + " 到";
    }

    static bool DispatchOnField(int id)
    {
        try { return GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ.FindFieldDispatchObject(id) != null; } catch { return false; }
    }

    static bool CastleOnField()
    {
        var field = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ;
        if (field == null) return false;
        try { return field.FindFieldEvilCastleRewardObject() != null; } catch { return false; }
    }

    static bool DoomOnField()
    {
        var field = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ;
        if (field == null) return false;
        try { return field.FindFieldTotalWarRewardObject(ὣὢὤὦὡὨὨὫὮὮὠ.ὩὨὩὮὯὯὨὯὭὬὧ) != null; } catch { return false; }
    }

    static string FollowersOnField(List<int> ready)
    {
        var field = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ;
        if (field == null) return "不在大厅 / 野外，场上没有随从";
        int walkers = 0;
        bool castle = false, doom = false;
        foreach (int id in ready) { try { if (field.FindFieldDispatchObject(id) != null) walkers++; } catch { } }
        try { castle = field.FindFieldEvilCastleRewardObject() != null; } catch { }
        try { doom = field.FindFieldTotalWarRewardObject(ὣὢὤὦὡὨὨὫὮὮὠ.ὩὨὩὮὯὯὨὯὭὬὧ) != null; } catch { }
        return "场上随从：派遣 " + walkers + " 个" + (castle ? "、恶魔城" : "") + (doom ? "、末日之书" : "");
    }

    // 与游戏点随从时恶魔城回调相同：弹奖励、随从离场
    static void CastleRewardShown(List<ὩὦὤὩὪὣὩὤὫὩὡ> rewards)
    {
        try
        {
            var field = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ;
            if (field == null || rewards == null || rewards.Count == 0) return;
            field.PlayGetItemAnimationAndAutoMountPopup(rewards);
            var walker = field.FindFieldEvilCastleRewardObject();
            if (walker != null)
            {
                walker.SetActiveInteractionButtionUI(false);
                walker.PlayGetItemAnimationAndMoveToOutOfScreen();
            }
        }
        catch { }
    }

    IEnumerator DailyFollowers(DailyTask t)
    {
        dailyAllExtra = new List<string>();
        yield return DailySend(t, "查恶魔城每日奖励", () => ὫὩὤὮὬὠὨὤὡὩὯ.ὠὫὬὡὮὩὨὨὨὫὪ(false, null), true);
        bool castleKnown = DailyOk();
        yield return DailySend(t, "查末日之书每日奖励", () => ὧὠὢὥὫὡὢὡὮὯὨ.ὣὯὣὡὨὤὬὪὩὧὤ(null, false), true);
        bool doomKnown = DailyOk();
        var ready = ReadyDispatchIds();
        int workingBefore = WorkingDispatchCount();
        bool castle = castleKnown && ὫὩὤὮὬὠὨὤὡὩὯ.ὧὭὥὫὡὮὫὨὯὥὤ;
        bool doom = doomKnown && ὧὠὢὥὫὡὢὡὮὯὨ.ὭὬὪὧὬὠὧὭὫὮὪ;
        bool autoDispatch = ὬὫὡὥὬὭὯὤὯὫὤ.ὤὠὤὮὦὥὣὢὬὣὥ;
        DailyLog(t.Name + "：领之前——到时间的派遣 " + ready.Count + " 队（另有 " + workingBefore + " 队在派遣中），恶魔城" + (castleKnown ? (castle ? "可领" : "今天已领") : "查不到") +
            "，末日之书" + (doomKnown ? (doom ? "可领" : "今天已领") : "查不到") + "；" + FollowersOnField(ready) + "；游戏「自动派遣」" + (autoDispatch ? "开" : "关"));
        // 今天已经领过的（游戏说「不可领」）；重复执行时三样都没有可领的就整项跳过，不发领奖请求
        var claimed = new List<string>();
        if (castleKnown && !castle) claimed.Add("恶魔城每日");
        if (doomKnown && !doom) claimed.Add("末日之书每日");
        string waiting = NextDispatchText();
        if (ready.Count == 0 && !castle && !doom)
        {
            if (claimed.Count > 0) t.State = "already";
            t.Result = (claimed.Count > 0 ? "已做过，自动跳过：" + string.Join("、", claimed.ToArray()) + "今天已领" : "没有可领的（恶魔城 / 末日之书查不到）") +
                (waiting != "" ? "；" + waiting : "；没有到时间的派遣");
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }

        // ⓪ 有到时间的派遣、场上却没有对应的随从：游戏点随从时只收场上看得到的那几队，可接着的自动再派会把没收的也一起派，
        //    服务器拒绝并弹「已完成派遣。, error:104308」（12-19、12-22 实机；游戏 ὪὡὬὦὥὪὠὭὦὭὧ.cs 点随从函数 + 自动再派）。先直接收队，再点随从领另外两样
        int hidden = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ == null ? 0 : ready.Count(id => !DispatchOnField(id));
        if (hidden > 0)
            yield return DailySendAll(t, "场上少 " + hidden + " 队的随从，先直接收天赋派遣 " + ready.Count + " 队", () => ὪὡὬὦὥὪὠὭὦὭὧ.ὧὧὫὧὫὢὯὭὡὡὩ(ready));

        // ① 与玩家点随从完全相同（要在大厅 / 野外，且要领的随从全部都在场上，否则游戏内部 FindFieldTotalWarRewardObject 会抛 NRE）
        var curReady = ReadyDispatchIds();
        bool hasField = GameFieldManager.ὮὢὬὢὡὠὯὠὬὥὧ != null;
        if (!hasField)
        {
            DailyLog(t.Name + "：不在大厅 / 野外，改为逐个领取");
        }
        else if (hidden > 0 && curReady.Count > 0)
        {
            DailyLog(t.Name + "：派遣没收成，这次不点随从（会弹报错窗），改为逐个领取");
        }
        else if (hidden > 0 && !castle && !doom)
        {
            // 只有派遣可领，上面已经收了
        }
        else if (curReady.Count == 0 && !castle && !doom)
        {
            // 三样都已领完
        }
        else
        {
            var missingWalkers = new List<string>();
            if (curReady.Any(id => !DispatchOnField(id))) missingWalkers.Add("派遣");
            if (castle && !CastleOnField()) missingWalkers.Add("恶魔城");
            if (doom && !DoomOnField()) missingWalkers.Add("末日之书");
            if (missingWalkers.Count > 0)
            {
                DailyLog(t.Name + "：场上缺少随从（" + string.Join("、", missingWalkers.ToArray()) + "），跳过点随从合并领取，改为逐个补领");
            }
            else
            {
                yield return DailySendAll(t, "点随从一次领齐", () => ὪὡὬὦὥὪὠὭὦὭὧ.ὬὬὤὯὥὢὠὨὠὬὩ(null));
                if (ὡὦὥὮὣὦὦὢὥὠὣ.ὩὩὤὮὦὣὧὫὫὪὩ)
                {
                    // 合并弹窗那一步没走到（某个回应没回来或被拒）：把「攒着一起弹」的标志放下，免得后面的领取被吞掉弹窗
                    ὡὦὥὮὣὦὦὢὥὠὣ.ὩὩὤὮὦὣὧὫὫὪὩ = false;
                    DailyLog(t.Name + "：合并弹窗没走到，已复位");
                }
            }
        }

        // ② 没领到的逐个补领（不在大厅、场上没有对应随从、或某个请求失败时）
        var left = ReadyDispatchIds();
        if (left.Count > 0 && !dailyStopAsked)
            yield return DailySend(t, "补领天赋派遣 " + left.Count + " 队", () => ὪὡὬὦὥὪὠὭὦὭὧ.ὧὧὫὧὫὢὯὭὡὡὩ(left), true);
        if (castleKnown && ὫὩὤὮὬὠὨὤὡὩὯ.ὧὭὥὫὡὮὫὨὯὥὤ && !dailyStopAsked)
            yield return DailySend(t, "补领恶魔城每日奖励", () => ὫὩὤὮὬὠὨὤὡὩὯ.ὪὭὨὤὮὠὪὪὮὪὢ(CastleRewardShown), true);
        if (doomKnown && ὧὠὢὥὫὡὢὡὮὯὨ.ὭὬὪὧὬὠὧὭὫὮὪ && !dailyStopAsked)
            yield return DailySend(t, "补领末日之书每日奖励", () => ὧὠὢὥὫὡὢὡὮὯὨ.ὢὫὩὪὢὡὧὬὢὭὬ(null, false), true);

        // ③ 按游戏缓存对账：派遣领了的会从缓存删掉，恶魔城 / 末日之书领了会把「可领」标志放下
        if (left.Count > 0 || dailyAllExtra.Count > 0) yield return new WaitForSecondsRealtime(1f);
        var still = ReadyDispatchIds();
        int workingAfter = WorkingDispatchCount();
        bool castleLeft = castleKnown && ὫὩὤὮὬὠὨὤὡὩὯ.ὧὭὥὫὡὮὫὨὯὥὤ;
        bool doomLeft = doomKnown && ὧὠὢὥὫὡὢὡὮὯὨ.ὭὬὪὧὬὠὧὭὫὮὪ;
        var got = new List<string>();
        var missing = new List<string>();
        int dispatchGot = ready.Count(id => !still.Contains(id));
        if (dispatchGot > 0) got.Add("天赋派遣 " + dispatchGot + " 队");
        if (castle && !castleLeft) got.Add("恶魔城每日");
        if (doom && !doomLeft) got.Add("末日之书每日");
        if (still.Count > 0) missing.Add("天赋派遣 " + still.Count + " 队");
        if (castleLeft) missing.Add("恶魔城每日");
        if (doomLeft) missing.Add("末日之书每日");
        t.Done = got.Count;
        string redispatch = workingAfter > workingBefore ? "；游戏按「自动派遣」又派出 " + (workingAfter - workingBefore) + " 队"
            : (dispatchGot > 0 ? (autoDispatch ? "；没有自动再派（催化剂不够或没有可派的角色）" : "；游戏「自动派遣」关着，没再派") : "");
        t.Result = (got.Count > 0 ? "领了：" + string.Join("、", got.ToArray()) : "一样都没领到") + redispatch +
            (claimed.Count > 0 ? "；之前已领过：" + string.Join("、", claimed.ToArray()) : "");
        if (missing.Count > 0) { t.State = "fail"; t.Result += "；没领到：" + string.Join("、", missing.ToArray()) + "（看 daily.log）"; }
        DailyLog(t.Name + "：领之后——" + FollowersOnField(still) + "，派遣中 " + workingAfter + " 队");
    }

    // 公会签到。协议里没有单独的签到请求：玩家在大厅点「公会」时游戏发 GuildInfoRequest（ὯὮὨὮὣὩὤὨὦὬὦ.ὭὡὢὪὯὣὦὫὢὮὮ），
    // 服务器在当天第一次收到时签到，回应 IsAttendance = 这次刚签上；今天已经签过再进，IsAttendance = false。
    // 所以进一次公会本身就是「查状态 + 签到」，一个请求约 1 秒，不另外查。
    // 不用 GuildInitInfoRequest 查状态（0.4.5–0.4.7 用过）：游戏的发送函数第二个参数 false 时回应交给 GuildInfo 的处理函数强转，
    // 抛异常后游戏判 NET_COMMON_EX 断线；true 时回调只在登录批量收包时才调用，平时没人处理，只能干等超时。
    // 回应里没有道具字段，奖励随 Notify.IsNewMail 进邮箱（ὦὬὦὢὠὬὧὠὧὨὫ.ὥὢὮὬὡὥὯὩὫὭὥ 由 false 变 true 时可确认）。
    IEnumerator DailyGuild(DailyTask t)
    {
        if (ὯὮὨὮὣὩὤὨὦὬὦ.ὨὩὡὦὡὬὨὤὬὣὢ == Define_GuildMemberRole.GuildRoleNone) { t.Result = "没有加入公会"; yield break; }

        // 与玩家点大厅「公会」相同：游戏发 GuildInfoRequest，服务器在这一步签到
        bool mailBefore = ὦὬὦὢὠὬὧὠὧὨὫ.ὥὢὮὬὡὥὯὩὫὭὥ;
        yield return DailySend(t, "进公会（服务器在这一步签到）", () => ὯὮὨὮὣὩὤὨὦὬὦ.ὭὡὢὪὯὣὦὫὢὮὮ(null, false));
        if (!DailyOk()) yield break; // DailySend 已写好失败原因
        bool attended = false, hasGuild = true, parsed = false;
        try
        {
            var reply = GuildInfoResponse.Parser.ParseFrom(dailyReply.Data);
            attended = reply.IsAttendance;
            hasGuild = reply.GuildInfo != null && reply.GuildInfo.GuildBaseInfo != null;
            parsed = true;
        }
        catch { }
        if (!parsed) { t.State = "fail"; t.Result = "进了公会，但读不懂回应，签到未确认"; yield break; }
        if (!hasGuild) { t.Result = "服务器说没有公会（可能已被移出）"; yield break; }

        // 与玩家看过公会界面相同：放下大厅公会按钮的签到红点；签到弹窗的标志也收掉，免得之后手动进公会时再弹、误以为那时才签上
        ὯὮὨὮὣὩὤὨὦὬὦ.ὠὩὥὠὫὪὨὫὤὣὬ = false;
        ὯὮὨὮὣὩὤὨὦὬὦ.ὮὦὭὦὡὪὥὣὣὢὩ();
        try { ὢὮὮὠὬὦὡὣὯὯὥ.ὧὬὣὮὯὫὧὪὥὬὧ(); } catch { }

        if (!attended)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：服务器说今天已签到";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            DailyLog(t.Name + "：进公会的回应没说刚签上 = 今天已签过");
            yield break;
        }
        // 新邮件通知可能比回应稍晚到：最多再等 1.5 秒
        if (!mailBefore)
        {
            float start = Time.realtimeSinceStartup;
            while (!ὦὬὦὢὠὬὧὠὧὨὫ.ὥὢὮὬὡὥὯὩὫὭὥ && Time.realtimeSinceStartup - start < 1.5f) yield return null;
        }
        bool mailNew = !mailBefore && ὦὬὦὢὠὬὧὠὧὨὫ.ὥὢὮὬὡὥὯὩὫὭὥ;
        DailyLog(t.Name + "：回应说刚签上，新邮件提醒" + (mailNew ? "刚出现" : mailBefore ? "之前就亮着" : "没出现"));
        Got(t, "签到了" + (mailNew ? "；奖励发进了邮箱" : mailBefore ? "；奖励应在邮箱（之前就有新邮件提醒，分不出来）" : "；没看到新邮件提醒，奖励去向待核对"));
    }

    // ================= 经营收益 =================

    // 与 ὬὦὩὪὦὮὣὨὧὥὠ.ὯὣὤὭὥὩὠὢὥὯὡ(false)（ὬὦὩὪὦὮὣὨὧὥὠ.cs:180-193）相同的累计时长计算（按服务器时间截断到上限）
    static TimeSpan SettleElapsed(long receiptTimeMs, double maxSeconds)
    {
        if (receiptTimeMs <= 0 || maxSeconds <= 0) return TimeSpan.Zero;
        DateTime start = ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.UnixTimeStampToDateTime(receiptTimeMs);
        DateTime end = start.AddSeconds(maxSeconds);
        DateTime now = ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.Now();
        TimeSpan span = (now < end ? now : end) - start;
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    static string FormatDurationSec(int totalSeconds)
    {
        if (totalSeconds < 60) return totalSeconds + " 秒";
        if (totalSeconds % 60 == 0) return (totalSeconds / 60) + " 分钟";
        return (totalSeconds / 60) + " 分 " + (totalSeconds % 60) + " 秒";
    }

    static bool TrapCanSettle(out double elapsedSec, out int freqSec)
    {
        freqSec = int.MaxValue;
        elapsedSec = 0;
        if (ὫὮὣὦὮὯὩὬὫὫὡ.ὢὭὧὫὢὨὢὭὮὥὤ != null)
            freqSec = ὦὦὦὣὣὫὦὩὫὫὫ.ὥὫὯὬὭὪὨὡὭὣὡ(ὫὮὣὦὮὯὩὬὫὫὡ.ὢὭὧὫὢὨὢὭὮὥὤ.BoatLevel);
        double maxSec = ὦὦὦὣὣὫὦὩὫὫὫ.ὥὢὩὩὬὧὨὠὢὪὨ != null ? ὦὦὦὣὣὫὦὩὫὫὫ.ὥὢὩὩὬὧὨὠὢὪὨ.FishTrapMaxTime : 0;
        elapsedSec = SettleElapsed(ὫὮὣὦὮὯὩὬὫὫὡ.ὪὯὯὧὭὪὪὪὣὢὪ, maxSec).TotalSeconds;
        return freqSec > 0 && freqSec < int.MaxValue && (double)freqSec <= elapsedSec;
    }

    static bool CafeCanSettle(out double elapsedMin, out double minMin)
    {
        var def = ὬὡὦὧὪὨὣὯὤὮὥ.ὤὫὠὬὨὡὥὤὯὩὡ;
        minMin = def != null ? def.MinRewardTime : 0;
        double maxSec = def != null ? def.MaxRewardTime * 60.0 : 0;
        var info = ὩὢὦὡὠὪὭὯὠὯὩ.ὡὪὫὬὭὫὥὩὢὤὩ;
        elapsedMin = info != null ? SettleElapsed(info.RewardReceiptTime, maxSec).TotalMinutes : 0;
        return def != null && info != null && info.RewardReceiptTime > 0 && minMin <= elapsedMin;
    }

    // 渔笼收获：先用 ὫὮὣὦὮὯὩὬὫὫὡ.ὩὭὢὩὦὦὨὬὩὬὡ(false, null) 刷新渔笼状态（DailySettlementUI.SetUI:904），
    // 按 FishingTrapSettlementButton.IsUnlocked / IsCanSettlement 与 ὯὢὫὢὪὧὫὡὥὪὦ.ὯὫὫὥὤὡὮὤὡὢὩ / ὪὭὫὪὤὦὬὫὪὯὡ 判断解锁及是否满 FishTrapFrequency 秒。
    // 领取调用 ὫὮὣὦὮὯὩὬὫὫὡ.ὣὧὯὣὠὮὢὢὪὤὭ(sell, false, 回调, false)（ὯὢὫὢὪὧὫὡὥὪὦ.cs:221-230：第 2 参 showPopup=false、第 4 参 showLoading=false）；
    // 结算界面自动卖鱼读 PlayerPrefs("AvatarFishTrapResultPopupUI_IsOnAutoSell", 1)，本插件保持终端选项 trapAutoSell（12-09 起默认 true）。
    // 回应 handler 会更新 ὪὯὯὧὭὪὪὪὣὢὪ 与游戏日程，领完再查一次向服务器核对。
    IEnumerator DailyTrap(DailyTask t)
    {
        if (!ὡὦὥὮὣὦὦὢὥὠὣ.ὣὤὣὮὬὦὭὣὫὫὫ(Define_ContentOpenType.ContentUnlockFishingTrap, 1)) { t.Result = "渔笼还没解锁"; yield break; }

        yield return DailySend(t, "查询渔笼状态", () => ὫὮὣὦὮὯὩὬὫὫὡ.ὩὭὢὩὦὦὨὬὩὬὡ(false, null));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发查询请求，渔笼状态未知"; yield break; }
        if (!DailyOk()) yield break;

        if (ὫὮὣὦὮὯὩὬὫὫὡ.ὪὯὯὧὭὪὪὪὣὢὪ <= 0) { t.Result = "渔笼还没解锁（还没开始累计）"; yield break; }

        double elapsedSec;
        int freqSec;
        bool canSettle = TrapCanSettle(out elapsedSec, out freqSec);
        bool sell = DailyFlag("trapAutoSell", true);
        var user = ὡὦὥὮὣὦὦὢὥὠὣ.ὮὨὤὩὫὩὨὤὡὥὮ;
        var fishInven = ὫὮὣὦὮὯὩὬὫὫὡ.ὦὡὢὠὯὤὦὫὦὡὩ();
        int fishCount = fishInven != null ? fishInven.Count : 0;
        int fishCap = user != null ? user.FishingFishInvenSlot : 0;
        DailyLog(t.Name + "：领之前——" + (canSettle ? "可收获" : "未满（" + (int)elapsedSec + "/" + freqSec + " 秒）") +
            "，自动卖鱼=" + (sell ? "开" : "关") + (sell ? "" : "，鱼篓 " + fishCount + "/" + fishCap));

        if (!canSettle)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：上次收获后只过了 " + FormatDurationSec((int)elapsedSec) + "（需满 " + FormatDurationSec(freqSec) + "）";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }
        // 对应 ὯὢὫὢὪὧὫὡὥὪὦ.cs:202-218：不自动卖鱼且鱼篓满时游戏不会发请求
        if (!sell && fishCap > 0 && fishCount >= fishCap)
        {
            t.Result = "鱼篓已满（" + fishCount + "/" + fishCap + "），不自动卖鱼时无法收获";
            yield break;
        }

        List<ὩὦὤὩὪὣὩὤὫὩὡ> trapRewards = null;
        yield return DailySend(t, "领渔笼收益", () => ὫὮὣὦὮὯὩὬὫὫὡ.ὣὧὯὣὠὮὢὢὪὤὭ(sell, false, rewards =>
        {
            try { if (rewards != null) trapRewards = new List<ὩὦὤὩὪὣὩὤὫὩὡ>(rewards); }
            catch { }
        }, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发收获请求"; yield break; }
        if (!DailyOk()) yield break;

        string rewardText = SettleShort(SettleRewardText(trapRewards), 100);
        DailyLog(t.Name + "：收获回应：" + (rewardText != "" ? rewardText : "回应里没有道具"));

        yield return DailySend(t, "向服务器核对", () => ὫὮὣὦὮὯὩὬὫὫὡ.ὩὭὢὩὦὦὨὬὩὬὡ(false, null), true);
        bool verified = DailyOk();
        double afterSec;
        int afterFreq;
        bool afterCan = TrapCanSettle(out afterSec, out afterFreq);
        DailyLog(t.Name + "：领之后——" + (!verified ? "核对没成功" : afterCan ? "服务器仍显示可收获（" + (int)afterSec + "/" + afterFreq + " 秒）" : "已重置累计（" + (int)afterSec + "/" + afterFreq + " 秒）"));
        if (verified && afterCan)
        {
            t.State = "fail";
            t.Result = "收获回应成功，但服务器仍显示可收获（看 daily.log）";
            yield break;
        }
        Got(t, "领了：" + (rewardText != "" ? rewardText : "回应里没有道具") + (sell ? "（鱼已自动卖出）" : "") + (verified ? "" : "；核对请求没成功，以收获回应为准"));
    }

    // 餐馆营业额 + 常客笔记：先按 CafeteriaSettlementButton.IsUnlocked / ὤὣὬὮὭὣὣὥὠὦὫ.ὯὫὫὥὤὡὮὤὡὢὩ 查解锁并刷新餐馆 / 常客笔记数据，
    // 按 ὤὣὬὮὭὣὣὥὠὦὫ.ὪὭὫὪὤὦὬὫὪὯὡ（满 MinRewardTime 分钟）判断营业额，按 ὩὢὦὡὠὪὭὯὠὯὩ.ὬὤὥὩὪὪὨὠὫὩὥ() 判断常客笔记。
    // 营业额调用 ὩὢὦὡὠὪὭὯὠὯὩ.ὩὠὩὯὮὠὦὦὩὬὦ(false, 回调, false)（与每日结算 ὤὣὬὮὭὣὣὥὠὦὫ.cs:202-213 完全相同：showPopup=false, showLoading=false），
    // 回调里调 ὢὮὮὠὬὦὡὣὯὯὥ.ὣὨὥὫὦὢὠὯὮὮὩ() 刷新任务红点（MenuUI.UpdateMissionPassIssue 是界面刷新，不调）。常客笔记保留在餐馆结算之后。
    IEnumerator DailyCafe(DailyTask t)
    {
        if (!ὡὦὥὮὣὦὦὢὥὠὣ.ὣὤὣὮὬὦὭὣὫὫὫ(Define_ContentOpenType.ContentUnlockDating, 1)) { t.Result = "餐馆还没解锁"; yield break; }

        yield return DailySend(t, "查询餐馆状态", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὥὫὨὬὢὮὦὬὯὦὯ(false, null));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发查询请求，餐馆状态未知"; yield break; }
        if (!DailyOk()) yield break;

        if (ὩὢὦὡὠὪὭὯὠὯὩ.ὡὪὫὬὭὫὥὩὢὤὩ == null) { t.Result = "餐馆还没解锁"; yield break; }

        // 平时只在进餐厅背包时才拉常客笔记，这里先拉一次避免未进餐厅时漏领
        yield return DailySend(t, "查询常客笔记", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὯὪὪὮὧὭὫὤὨὡὥ(null), true);

        double elapsedMin, minMin;
        bool canCafe = CafeCanSettle(out elapsedMin, out minMin);
        bool canNote = ὩὢὦὡὠὪὭὯὠὯὩ.ὬὤὥὩὪὪὨὠὫὩὥ();
        DailyLog(t.Name + "：领之前——营业额" + (canCafe ? "可领（已攒 " + (int)elapsedMin + " 分钟）" : "未满（" + (int)elapsedMin + "/" + (int)minMin + " 分钟）") +
            "，常客笔记" + (canNote ? "可领" : "没有可领的"));

        if (!canCafe && !canNote)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：上次结算后只过了 " + (int)elapsedMin + " 分钟（需满 " + (int)minMin + " 分钟），常客笔记也没有可领的";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }

        bool claimedCafe = false, claimedNote = false;
        if (canCafe)
        {
            List<ὩὦὤὩὪὣὩὤὫὩὡ> cafeRewards = null;
            yield return DailySend(t, "领餐馆营业额", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὩὠὩὯὮὠὦὦὩὬὦ(false, rewards =>
            {
                try
                {
                    if (rewards != null) cafeRewards = new List<ὩὦὤὩὪὣὩὤὫὩὡ>(rewards);
                    // 对应 ὤὣὬὮὭὣὣὥὠὦὫ.cs:206：领完刷新任务红点缓存（207-211 行的 MenuUI.UpdateMissionPassIssue 是界面刷新，不调）
                    ὢὮὮὠὬὦὡὣὯὯὥ.ὣὨὥὫὦὢὠὯὮὮὩ();
                }
                catch { }
            }, false));
            if (!dailySent) { t.State = "fail"; t.Result = "游戏没发领餐馆营业额请求"; yield break; }
            if (!DailyOk()) yield break;

            claimedCafe = true;
            string cafeText = SettleShort(SettleRewardText(cafeRewards), 100);
            DailyLog(t.Name + "：营业额回应：" + (cafeText != "" ? cafeText : "回应里没有道具"));
            Got(t, cafeText != "" ? "领了：" + cafeText : "营业额已领（回应无道具）");
        }

        if (canNote && !dailyStopAsked)
        {
            yield return DailySend(t, "领常客笔记奖励", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὠὭὬὢὤὠὮὩὪὨὨ(null), true);
            if (DailyOk())
            {
                claimedNote = true;
                string noteText = "";
                try
                {
                    var reply = CafeteriaRegularCostumeNoteAllRewardResponse.Parser.ParseFrom(dailyReply.Data);
                    if (reply != null && reply.RewardInfo != null)
                    {
                        var noteRewards = new List<ὩὦὤὩὪὣὩὤὫὩὡ>();
                        ὨὬὤὠὨὮὢὢὣὭὫ.ὣὬὩὢὧὠὤὤὩὤὭ(reply.RewardInfo, ref noteRewards);
                        noteText = SettleShort(SettleRewardText(noteRewards), 100);
                    }
                }
                catch { }
                DailyLog(t.Name + "：常客笔记回应：" + (noteText != "" ? noteText : "回应里没有道具"));
                Got(t, noteText != "" ? "常客笔记领了：" + noteText : "常客笔记已领");
            }
        }

        bool verified = true;
        if (claimedCafe)
        {
            yield return DailySend(t, "核对餐馆营业额", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὥὫὨὬὢὮὦὬὯὦὯ(false, null), true);
            if (!DailyOk()) verified = false;
        }
        if (claimedNote && !dailyStopAsked)
        {
            yield return DailySend(t, "核对常客笔记", () => ὩὢὦὡὠὪὭὯὠὯὩ.ὯὪὪὮὧὭὫὤὨὡὥ(null), true);
            if (!DailyOk()) verified = false;
        }
        double afterMin, afterMinReq;
        bool afterCafe = CafeCanSettle(out afterMin, out afterMinReq);
        bool afterNote = ὩὢὦὡὠὪὭὯὠὯὩ.ὬὤὥὩὪὪὨὠὫὩὥ();
        DailyLog(t.Name + "：领之后——" + (!verified ? "核对没成功" : "营业额=" + (afterCafe ? "仍可领" : "已重置（" + (int)afterMin + " 分钟）") + "，常客笔记=" + (afterNote ? "仍可领" : "已领完")));
        if (verified && ((claimedCafe && afterCafe) || (claimedNote && afterNote)))
        {
            t.State = "fail";
            t.Result += "；但核对时服务器仍显示可领（看 daily.log）";
        }
    }

    // 助手工作情况：先按 LifeHelperRewardSettlementButton.IsUnlocked / ὭὩὬὢὦὭὠὦὬὬὪ.ὯὫὫὥὤὡὮὤὡὢὩ 查 ὢὪὯὬὫὨὢὥὦὫὧ.ὧὡὫὮὭὬὪὫὫὭὯ()，
    // 再调 ὢὪὯὬὫὨὢὥὦὫὧ.ὧὭὧὤὮὣὫὣὣὣὮ(null) 刷新（DailySettlementUI.SetUI:906），并用 ὢὪὯὬὫὨὢὥὦὫὧ.ὮὭὩὤὤὩὬὮὨὩὫ() 判断是否已攒够产出周期。
    // 领取调用 ὢὪὯὬὫὨὢὥὦὫὧ.ὠὦὠὨὩὡὣὢὭὥὫ(false, 回调, false)（与每日结算 ὭὩὬὢὦὭὠὦὬὬὪ.cs:189-194 完全相同：showPopup=false, showLoading=false），
    // 回应 handler 会更新 HelperInfo、清空 ὪὬὮὮὩὢὡὦὢὨὭ 并刷新生活助手日程，领完再查一次向服务器核对。
    IEnumerator DailyLife(DailyTask t)
    {
        if (!ὢὪὯὬὫὨὢὥὦὫὧ.ὧὡὫὮὭὬὪὫὫὭὯ()) { t.Result = "生活助手还没解锁或没有派出工作中的助手"; yield break; }

        yield return DailySend(t, "查询助手工作状态", () => ὢὪὯὬὫὨὢὥὦὫὧ.ὧὭὧὤὮὣὫὣὣὣὮ(null));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发查询请求，助手状态未知"; yield break; }
        if (!DailyOk()) yield break;

        bool canSettle = ὢὪὯὬὫὨὢὥὦὫὧ.ὮὭὩὤὤὩὬὮὨὩὫ();
        int previewCount = ὢὪὯὬὫὨὢὥὦὫὧ.ὪὬὮὮὩὢὡὦὢὨὭ != null ? ὢὪὯὬὫὨὢὥὦὫὧ.ὪὬὮὮὩὢὡὦὢὨὭ.Count : 0;
        DailyLog(t.Name + "：领之前——" + (canSettle ? "可结算（预览 " + previewCount + " 项）" : "未攒够一个产出周期"));
        if (!canSettle)
        {
            t.State = "already";
            t.Result = "已做过，自动跳过：助手还没攒够一次产出时间";
            string last = LastDoneText(t);
            if (last != "") t.Result += "（" + last + "）";
            yield break;
        }

        List<ὩὦὤὩὪὣὩὤὫὩὡ> lifeRewards = null;
        yield return DailySend(t, "领生活助手奖励", () => ὢὪὯὬὫὨὢὥὦὫὧ.ὠὦὠὨὩὡὣὢὭὥὫ(false, rewards =>
        {
            try { if (rewards != null) lifeRewards = new List<ὩὦὤὩὪὣὩὤὫὩὡ>(rewards); }
            catch { }
        }, false));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发领奖请求"; yield break; }
        if (!DailyOk()) yield break;

        string rewardText = SettleShort(SettleRewardText(lifeRewards), 100);
        DailyLog(t.Name + "：领奖回应：" + (rewardText != "" ? rewardText : "回应里没有道具"));

        yield return DailySend(t, "向服务器核对", () => ὢὪὯὬὫὨὢὥὦὫὧ.ὧὭὧὤὮὣὫὣὣὣὮ(null), true);
        bool verified = DailyOk();
        bool afterCan = ὢὪὯὬὫὨὢὥὦὫὧ.ὮὭὩὤὤὩὬὮὨὩὫ();
        DailyLog(t.Name + "：领之后——" + (!verified ? "核对没成功" : afterCan ? "仍显示可结算" : "已重置累计"));
        if (verified && afterCan)
        {
            t.State = "fail";
            t.Result = "领奖回应成功，但仍显示可结算（看 daily.log）";
            yield break;
        }
        Got(t, "领了：" + (rewardText != "" ? rewardText : "回应里没有道具") + (verified ? "" : "；核对请求没成功，以领奖回应为准"));
    }

    IEnumerator DailyHuntDispatch(DailyTask t)
    {
        if (!ὨὩὡὠὨὪὮὩὯὧὫ.ὬὭὪὠὨὪὦὩὠὩὭ()) { t.Result = "没有到时间的派遣"; yield break; }
        var field = typeof(ὨὩὡὠὨὪὮὩὯὧὫ).GetField("ὪὫὪὭὪὪὧὩὩὯὤ", BindingFlags.NonPublic | BindingFlags.Static);
        var cache = field == null ? null : field.GetValue(null) as IDictionary;
        if (cache == null) { t.State = "fail"; t.Result = "找不到派遣缓存（游戏更新后要重新核对）"; yield break; }
        var ready = new List<HuntDispatchDBInfo>();
        foreach (var value in cache.Values)
        {
            var info = value as HuntDispatchDBInfo;
            if (info != null && ὨὩὡὠὨὪὮὩὯὧὫ.ὣὬὭὩὫὤὢὡὪὥὧ(info.HuntDispatchGroupId, info.HuntDispatchId) < 0.0) ready.Add(info);
        }
        foreach (var info in ready)
        {
            if (dailyStopAsked) yield break;
            int group = info.HuntDispatchGroupId, id = info.HuntDispatchId;
            yield return DailySend(t, "狩猎派遣 " + group + "-" + id + " 收队", () => ὨὩὡὠὨὪὮὩὯὧὫ.ὭὮὤὮὡὤὫὢὣὨὪ(group, id, null), true);
            // R6：以前用 Got 拼「收队 n 队」，计数在加一之前写进文字、还会每队拼一遍；现在只记数，做完再写一句
            if (DailyOk()) t.Done++;
        }
        if (t.Done > 0) t.Result = "收队 " + t.Done + " 队" + (t.Done < ready.Count ? "（共 " + ready.Count + " 队到时间，其余没收成，看 daily.log）" : "");
    }

    // ================= 好感与剧情 =================

    // 快速咨询 DailyCounsel 在 tools/Friendship.cs（0.5.4 起按好感能不能涨挑服装）

    IEnumerator DailyStory(DailyTask t)
    {
        yield return DailySend(t, "刷新每日剧情", () => ὩὬὮὨὧὤὧὮὩὨὢ.ὪὭὬὢὠὠὧὢὪὢὩ(false, null), true);
        if (!DailyOk()) yield break;
        var field = typeof(ὩὬὮὨὧὤὧὮὩὨὢ).GetField("ὮὩὦὠὪὫὤὪὥὠὯ", BindingFlags.NonPublic | BindingFlags.Static);
        var cleared = field == null ? null : field.GetValue(null) as Dictionary<int, bool>;
        if (cleared == null) { t.State = "fail"; t.Result = "找不到每日剧情缓存（游戏更新后要重新核对）"; yield break; }
        foreach (int id in cleared.Where(p => !p.Value).Select(p => p.Key).ToList())
        {
            if (dailyStopAsked) yield break;
            int story = id;
            yield return DailySend(t, "每日剧情 " + story, () => ὩὬὮὨὧὤὧὮὩὨὢ.ὡὮὤὣὬὥὬὤὦὬὣ(story, null), true);
            if (DailyOk()) t.Done++;
        }
        if (t.Done > 0) t.Result = "看了 " + t.Done + " 段";
        else if (t.Result == "") t.Result = "今天的每日剧情都看过了";
    }

    // ================= 活动 =================

    // 活动任务领一遍的结果（活动任务一项和活动收尾 DailyEvents.cs 共用）
    sealed class MissionPass { public List<string> Claimed = new List<string>(); public int Skipped; }

    // 活动结束时间（Unix 毫秒）；查不到的排最后
    static long EventMissionEnd(long eventId)
    {
        try
        {
            EventScheduleDBInfo schedule = ὥὭὢὮὮὢὧὩὪὠὣ.ὯὦὯὡὪὦὩὣὤὯὫ(Define_EventType.EventMission, (int)eventId);
            return schedule != null ? schedule.EndDate : long.MaxValue;
        }
        catch { return long.MaxValue; }
    }

    IEnumerator DailyEventMission(DailyTask t)
    {
        var pass = new MissionPass();
        yield return RunEventMissions(t, pass);
        t.Done = pass.Claimed.Count;
        string skipped = pass.Skipped > 0 ? "跳过已结束的活动 " + pass.Skipped + " 个" : "";
        if (t.Done > 0) t.Result = "领了：" + string.Join("、", pass.Claimed.ToArray()) + (skipped != "" ? "；" + skipped : "");
        else if (t.Result == "") t.Result = "活动任务没有可领的" + (skipped != "" ? "（" + skipped + "）" : "");
    }

    // 刷新活动任务，再把开放中的活动逐个「全部领取」；先领快结束的（用户 12-06：防止活动过期）
    IEnumerator RunEventMissions(DailyTask t, MissionPass pass)
    {
        yield return DailySend(t, "刷新活动任务", () => ὩὠὨὯὠὦὭὤὦὬὫ.ὤὣὢὭὩὥὮὯὢὯὫ(null, false), true);
        if (!DailyOk()) yield break;
        var missions = ὩὠὨὯὠὦὭὤὦὬὫ.ὢὮὢὠὤὧὤὢὨὮὪ;
        var events = missions == null ? new List<long>() : missions.Select(m => m.EventId).Distinct().OrderBy(id => EventMissionEnd(id)).ToList();
        var claimedEvents = pass.Claimed;
        foreach (long eventId in events)
        {
            if (dailyStopAsked) yield break;
            int ready;
            EventMissionGroupTable group;
            try { ready = ὩὠὨὯὠὦὭὤὦὬὫ.ὫὧὧὧὫὤὥὢὯὣὧ((int)eventId); group = ὯὪὫὬὪὨὣὤὬὥὬ.ὯὪὤὪὥὦὡὪὯὡὠ((int)eventId); }
            catch { continue; } // 表里没有的旧活动
            if (ready <= 0 || group == null) continue;
            // 游戏的全部领取 ὯὠὪὧὮὨὫὮὠὠὯ 对活动任务（类型 2）只有一个不发请求的条件：活动日程没开（ὥὭὢὮὮὢὧὩὪὠὣ.ὥὯὤὬὣὣὡὧὯὪὠ）。
            // 先用同一个判断跳过，不占 0.6 秒间隔、不刷日志
            bool open = true;
            try { open = ὥὭὢὮὮὢὧὩὪὠὣ.ὥὯὤὬὣὣὡὧὯὪὠ(Define_EventType.EventMission, (int)eventId); } catch { }
            if (!open) { pass.Skipped++; continue; }
            var tabs = group.MissionGroupId.ToList();
            // 照游戏活动任务界面（EventMissionUI）判断每一页能不能领：
            // 类型 3 是按天开放的分页（页签叫 Day），第 i 页（从 0 起）要等活动开始满 i 天才解锁，没解锁的页发「全部领取」服务器回错误 6（弹窗 112006「尚未开放的任务」）；
            // 页签上的可领标记按这一页自己的任务算，没有可领任务的页也不发。
            int openTabs = int.MaxValue;
            if (group.EventMissionType == 3)
            {
                openTabs = 0;
                try
                {
                    EventScheduleDBInfo schedule = ὥὭὢὮὮὢὧὩὪὠὣ.ὯὦὯὡὪὦὩὣὤὯὫ(Define_EventType.EventMission, (int)eventId);
                    if (schedule != null) openTabs = (ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.Now() - ὩὧὮὭὫὧὤὮὯὠὯ.ὢὥὫὦὡὭὪὦὯὥὬ.UnixTimeStampToDateTime(schedule.StartDate)).Days;
                }
                catch { openTabs = 0; }
            }
            var lockedTabs = new List<int>();
            int pages = 0;
            bool firstTried = false;
            for (int tab = 0; tab < tabs.Count; tab++)
            {
                if (tabs[tab] == 0) continue;
                if (tab > openTabs) { lockedTabs.Add(tab + 1); continue; }
                // 按页取任务的函数只对类型 3 按页取，其他类型总是返回第 1 页的任务，所以只在类型 3 上按页判断
                if (group.EventMissionType == 3)
                {
                    int tabReady = 1;
                    try { tabReady = ὩὠὨὯὠὦὭὤὦὬὫ.ὫὧὧὧὫὤὥὢὯὣὧ(ὯὪὫὬὪὨὣὤὬὥὬ.ὡὮὧὨὢὦὫὬὪὦὩ(group, tab)); } catch { }
                    if (tabReady <= 0) continue;
                }
                int missionGroup = tabs[tab], tabIndex = tab;
                long evt = eventId;
                yield return DailySend(t, "活动 " + evt + " 第 " + (tab + 1) + " 页全部领取", () => ὧὮὢὬὢὫὫὠὭὮὤ.ὯὠὪὧὮὨὫὮὠὠὯ(missionGroup, 0, 2, evt, true, tabIndex, null, false), true);
                // R6：已结束的活动（12-02 实机是 16 / 17 / 18）每页都白试一次；第一页游戏就没发请求的，整个活动跳过
                if (!firstTried && !dailySent) { pass.Skipped++; DailyLog(t.Name + "：活动 " + evt + " 第一页游戏没发请求（多半已结束），跳过这个活动"); break; }
                firstTried = true;
                if (DailyOk()) pages++;
            }
            if (lockedTabs.Count > 0)
                DailyLog(t.Name + "：活动 " + eventId + " 是按天开放的任务（开始第 " + (openTabs + 1) + " 天），第 " + string.Join("、", lockedTabs.Select(n => n.ToString()).ToArray()) + " 页还没解锁，不领（游戏界面上这些页也锁着，领了服务器会拒绝）");
            if (pages > 0) claimedEvents.Add(EventMissionName(eventId) + "（" + pages + " 页）");
        }
    }

    // 活动任务的名字（活动表 EventNameTextId，编号在每页「全部领取」的日志里）；查不到用「活动 编号」。按类型取整张表再找，不用会抛异常的单条查询
    static string EventMissionName(long eventId)
    {
        try
        {
            var rows = ὢὮὪὢὦὭὡὩὮὭὩ.ὩὤὥὤὩὢὡὬὬὫὦ(Define_EventType.EventMission);
            var row = rows == null ? null : rows.FirstOrDefault(r => r != null && r.EventId == eventId);
            string name = row == null ? "" : EventText(row.EventNameTextId, false);
            if (name == "" && row != null) name = EventText(row.BannerFontLocalTextId, true);
            if (name != "") return name;
        }
        catch { }
        return "活动 " + eventId;
    }

    // 领取奖励和代币（0.6.12）：活动一览 → 烟花 → 活动商店免费商品 → 活动任务，各段结果拼在一起；每段先清掉上一段的状态。
    // 邮件后面的「活动收尾」（eventwrap，隐藏项）跟着它的开关
    IEnumerator DailyEventClaim(DailyTask t)
    {
        var parts = new List<string>();
        int done = 0;
        bool failed = false, already = false;
        if (!dailyStopAsked)
        {
            // 活动一览只读：列出来、更新活动卡片，不算完成数
            yield return DailyEventList(t);
            if (t.State == "fail") failed = true;
            if (t.Result != "") parts.Add("活动一览：" + t.Result);
            t.State = ""; t.Result = ""; t.Done = 0;
        }
        if (!dailyStopAsked)
        {
            yield return DailyFireworks(t);
            done += t.Done;
            if (t.State == "fail") failed = true;
            if (t.State == "already") already = true;
            if (t.Result != "") parts.Add("烟花：" + t.Result);
            t.State = ""; t.Result = ""; t.Done = 0;
        }
        if (!dailyStopAsked)
        {
            yield return DailyEventShopFree(t);
            done += t.Done;
            if (t.State == "fail") failed = true;
            if (t.State == "already") already = true;
            if (t.Result != "") parts.Add("商店：" + t.Result);
            t.State = ""; t.Result = ""; t.Done = 0;
        }
        if (!dailyStopAsked)
        {
            yield return DailyEventMission(t);
            done += t.Done;
            if (t.State == "fail") failed = true;
            if (t.State == "already") already = true;
            if (t.Result != "") parts.Add("活动任务：" + t.Result);
        }
        t.Done = done;
        t.Result = string.Join("；", parts.ToArray());
        if (failed) t.State = "fail";
        else if (done > 0) t.State = "done";
        else t.State = already ? "already" : "";
    }

    IEnumerator DailyFireworks(DailyTask t)
    {
        var schedule = ὥὭὢὮὮὢὧὩὪὠὣ.ὯὦὯὡὪὦὩὣὤὯὫ(Define_EventType.EventFireworks);
        if (schedule == null) yield break; // 今天没有烟花活动：不做、不写结果（领取奖励和代币里不显示）
        yield return DailySend(t, "刷新烟花活动", () => ὭὣὯὧὩὪὡὭὬὮὫ.ὨὡὨὮὫὨὫὮὧὠὥ(false), true);
        int groupId = schedule.EventId, scheduleId = schedule.Id;
        if (ὭὣὯὧὩὪὡὭὬὮὫ.ὭὦὨὢὬὪὯὯὮὭὠ(groupId)) { t.Result = "今天已领"; yield break; }
        yield return DailySend(t, "领烟花奖励", () => ὭὣὯὧὩὪὡὭὬὮὫ.ὯὯὬὠὨὯὡὤὨὩὭ(scheduleId, groupId, null), true);
        if (DailyOk()) Got(t, "已领");
    }

    // ================= 扫荡 =================

    sealed class SweepPick { public long Uid; public int Deck, Group, Id, Cost; }

    // 活动关卡：挑最新活动里「挑战全部完成 + 表里允许扫荡」的最贵（通常最难、奖励最好）一关，条件与 EventBattleUI 的扫荡按钮相同
    static SweepPick PickEventSweep()
    {
        var cache = ὫὫὫὬὠὪὮὤὪὩὣ.ὥὬὠὧὥὤὮὯὢὮὬ;
        if (cache == null) return null;
        SweepPick best = null;
        foreach (var info in cache.Values)
        {
            try
            {
                if (info == null) continue;
                var table = ὥὧὤὦὠὣὭὣὣὥὭ.ὧὣὩὪὥὭὨὪὩὮὧ(info.GroupId, info.Id);
                if (table == null || table.QuickBattlePossible != 1 || table.EventApCount <= 0) continue;
                var deck = ὭὡὯὢὭὯὠὫὬὪὢ.ὫὧὣὣὩὤὥὤὤὮὦ(table.BattleDeckId, true);
                if (deck == null || info.BattleChallengeIndex.Count != deck.BonusRewardId.Count) continue;
                var pick = new SweepPick { Uid = info.EventUid, Deck = table.BattleDeckId, Group = table.GroupId, Id = table.Id, Cost = table.EventApCount };
                if (best == null || pick.Uid > best.Uid || (pick.Uid == best.Uid && (pick.Cost > best.Cost || (pick.Cost == best.Cost && pick.Id > best.Id)))) best = pick;
            }
            catch { } // 表里没有的旧活动
        }
        return best;
    }

    IEnumerator DailyEventSweep(DailyTask t)
    {
        if (!ὫὫὫὬὠὪὮὤὪὩὣ.ὬὮὦὢὤὧὪὭὠὬὡ(ὥὦὯὯὡὧὨὯὣὭὧ.Battle, 0, 0)) { t.Result = "现在没有开放的活动关卡"; yield break; }
        yield return DailySend(t, "刷新活动关卡", () => ὫὫὫὬὠὪὮὤὪὩὣ.ὤὬὧὭὢὪὧὦὦὢὦ(), true);
        var pick = PickEventSweep();
        if (pick == null) { t.Result = "没有能扫荡的关（要先把挑战全部打完）"; yield break; }
        long ap = ὡὦὥὮὣὦὦὢὥὠὣ.ὬὭὭὮὭὠὭὠὡὫὩ(ὤὡὯὡὢὦὤὤὤὨὢ.FreeEventAP, false);
        int count = (int)Math.Min(100L, ap / pick.Cost);
        if (count <= 0) { t.Result = "免费活动 AP 不够扫一次（剩 " + ap + "，一次 " + pick.Cost + "）"; yield break; }
        ὦὯὤὥὡὯὣὨὧὪὪ.ὦὢὨὪὥὭὯὦὤὢὧ(count, delegate { });
        yield return DailySend(t, "活动关卡 " + pick.Group + "-" + pick.Id + " 扫荡 " + count + " 次", () => ὦὯὤὥὡὯὣὨὧὪὪ.ὦὫὡὤὪὨὮὮὠὦὯ((int)Define_BattleModeType.PackEventBattle, pick.Deck, pick.Group, pick.Id));
        if (DailyOk())
        {
            // 扫荡回应不带 AP，游戏界面是自己在本地扣的；不扣的话「今天还剩」和同一天再跑都会按扫前的值算（R6）
            EventApAfterSweep((long)count * pick.Cost);
            t.Done = count; t.Result = "扫了 " + count + " 次（关卡 " + pick.Group + "-" + pick.Id + "，花 " + count * pick.Cost + " 活动 AP）";
        }
    }

    IEnumerator DailyRogueSweep(DailyTask t)
    {
        yield return DailySend(t, "刷新救赎之塔", () => ὢὥὧὫὧὧὯὯὤὪὩ.ὡὥὧὢὡὪὦὦὩὣὧ(false, null), true);
        if (!DailyOk()) { if (t.Result == "") t.Result = "救赎之塔没开放或查不到"; yield break; }
        if (!ὢὥὧὫὧὧὯὯὤὪὩ.ὦὫὫὨὤὢὧὤὥὬὫ()) { t.Result = "正在一局里，不扫"; yield break; }
        // 0.6.0：字段没读错，0 = 服务器说本赛季还没有能快速通关的层（游戏大厅的按钮也是灰的）；按配置表最高层封顶，读到 0 时写诊断（R6）
        int level = RogueQuickClearFloor();
        if (level <= 0) { t.Result = "救赎之塔本赛季还没有能快速通关的层（" + RogueQuickClearDiag() + "）"; yield break; }
        int cost = ὯὡὫὠὥὠὦὥὣὫὮ.ὤὫὠὬὨὡὥὤὯὩὡ.RoguelikeApCount;
        long free = ὡὦὥὮὣὦὦὢὥὠὣ.ὬὭὭὮὭὠὭὠὡὫὩ(ὤὡὯὡὢὦὤὤὤὨὢ.RoguelikeTicketFree, false);
        int count = cost <= 0 ? 0 : (int)Math.Min(100L, free / cost);
        if (count <= 0) { t.Result = "免费门票不够（剩 " + free + "，一次 " + cost + "）"; yield break; }
        yield return DailySend(t, "救赎之塔第 " + level + " 层快速通关 " + count + " 次", () => ὢὥὧὫὧὧὯὯὤὪὩ.ὤὨὣὬὩὨὧὪὫὡὦ(level, count, false, delegate(bool ok) { }));
        if (DailyOk()) { t.Done = count; t.Result = "第 " + level + " 层扫了 " + count + " 次"; }
    }
}
