using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Proto.Design.common;
using Proto.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

// 一键日常「进入一次小屋」（每日任务要求，助手 0.5.4）。
// 小屋 = 游戏的 MyRoom。反编译（客户端 1F4C8DDE…）查明：
// - 每日任务条件 Define_MissionConditionType.McMyRoomVisit（34）客户端从不自己上报（拜访别人小屋的 McMyRoomVisitAnotherUser = 312 才由 MyRoomUI 上报），
//   所以计数在服务器那边：玩家点菜单「小屋」→ MyRoomController.LoadMyRoomSceneAndOpenUI<MyRoomUI>(自己) →
//   ServerRequestToMyRoomInfoAsync(SELF) → ὣὫὨὠὨὮὨὣὦὭὬ.ὮὯὢὫὮὪὤὡὨὪὯ()，它是进自己小屋时游戏发的唯一请求：
//   MyRoomUserInfoRequest { TargetOwnerIndex = 自己, All = true }（MyRoomController.cs:1068-1073，ὣὫὨὠὨὮὨὣὦὭὬ.cs:791-833）。
// - 这里调用同一个游戏函数（不切场景、不开界面），等回应后刷新任务，向服务器核对「进入小屋」任务的进度真的涨了。
//   服务器若只在别的条件下计数，结果会写「服务器没给任务计数」，下一步再考虑真的切进小屋场景。
// 做法与来源见 docs/planner/auto-daily.md §7。未实机验证。
public sealed partial class GearAssistant
{
    const int MissionMyRoomVisit = (int)Define_MissionConditionType.McMyRoomVisit;                 // 34 进入小屋
    const int MissionMyRoomVisitOther = (int)Define_MissionConditionType.McMyRoomVisitAnotherUser; // 312 拜访别人的小屋

    sealed class MissionRow
    {
        public MissionTable Table;
        public MissionDBInfo Info;
        public string Group;
        public string Title;
        public int Value { get { return Info == null ? 0 : Info.Value; } }
        public bool Done { get { return Info != null && (Info.IsComplete || Info.Value >= Table.ConditionValue); } }
        public string Text { get { return Group + "「" + Title + "」" + (Info != null && Info.IsComplete ? "已领" : Value + "/" + Table.ConditionValue); } }
    }

    // 每日 / 每周任务表里条件是 condition 的项（condition < 0 = 全部），带服务器进度（MissionDBInfo，刷新任务后才是最新）
    static List<MissionRow> MissionRows(int condition)
    {
        var rows = new List<MissionRow>();
        foreach (var group in new[] { ὬὣὡὣὩὭὠὡὭὪὠ.MG_DAILY, ὬὣὡὣὩὭὠὡὭὪὠ.MG_WEEKLY })
        {
            List<int> ids;
            try { ids = ὨὡὬὧὠὣὫὪὦὪὧ.ὯὧὭὪὢὬὠὧὢὡὦ(group); } catch { continue; }
            if (ids == null) continue;
            foreach (int id in ids)
            {
                var table = ὨὡὬὧὠὣὫὪὦὪὧ.ὮὢὣὢὪὤὡὮὫὢὥ(id);
                if (table == null || (condition >= 0 && table.ConditionType != condition)) continue;
                rows.Add(new MissionRow
                {
                    Table = table, Info = ὠὤὫὣὥὧὢὭὯὬὫ.ὣὪὠὣὫὧὡὬὩὪὦ(id), Group = group == ὬὣὡὣὩὭὠὡὭὪὠ.MG_DAILY ? "每日" : "每周",
                    Title = MissionTitle(table)
                });
            }
        }
        return rows;
    }

    static string MissionTitle(MissionTable table)
    {
        try
        {
            string text = ὨὧὣὮὢὬὣὩὯὦὩ.ὦὠὢὡὬὮὦὧὢὨὬ(table.TitleLocalTextId);
            if (!string.IsNullOrEmpty(text))
            {
                // 标题里的 {0} 是条件次数
                try { text = string.Format(text, table.ConditionValue); } catch { }
                return SettleItemLabel(text);
            }
        }
        catch { }
        return "任务 " + table.Id;
    }

    IEnumerator DailyMyRoom(DailyTask t)
    {
        if (!ὩὣὦὮὡὬὦὮὦὭὢ.ὩὯὣὨὥὥὩὭὪὣὥ(Define_ContentOpenType.ContentUnlockMyRoom, 1))
        {
            t.Result = "小屋还没解锁，跳过";
            yield break;
        }
        // 先刷新任务（MissionInfoRequest），看今天「进入小屋」做过没有
        yield return DailySend(t, "刷新任务", () => ὠὤὫὣὥὧὢὭὯὬὫ.ὦὥὡὢὩὡὩὣὯὩὩ(true, null, false), true);
        bool refreshed = DailyOk();
        // 记一次今天每日任务的全貌（标题 / 条件编号 / 进度），以后核对别的每日任务（如咨询）用
        if (refreshed) LogDailyMissions(t);
        var visit = refreshed ? MissionRows(MissionMyRoomVisit) : new List<MissionRow>();
        foreach (var other in refreshed ? MissionRows(MissionMyRoomVisitOther) : new List<MissionRow>())
            DailyLog(t.Name + "：另有拜访别人小屋的任务 " + other.Text + "（条件 312，要真的去别人小屋看，助手不做）");
        if (visit.Count > 0 && visit.All(row => row.Done))
        {
            t.State = "already";
            t.Result = "今天已进过小屋：" + string.Join("、", visit.Select(row => row.Text).ToArray());
            yield break;
        }

        // 与玩家点菜单「小屋」时游戏发的同一个请求：ὣὫὨὠὨὮὨὣὦὭὬ.ὮὯὢὫὮὪὤὡὨὪὯ()（async，返回 UniTask，插件没引用 UniTask，用反射调、不等它的返回值，
        // DailySend 会等它发出的 MyRoomUserInfoRequest 的回应）
        yield return DailySend(t, "进入小屋（拉自己的小屋数据）", () => GameCall("ὣὫὨὠὨὮὨὣὦὭὬ", "ὮὯὢὫὮὪὤὡὨὪὯ"));
        if (!dailySent) { t.State = "fail"; t.Result = "游戏没发进入小屋的请求"; yield break; }
        if (!DailyOk()) yield break;
        if (dailyReply != null && dailyReply.Kind != "MyRoomUserInfoRequest")
            DailyLog(t.Name + "：游戏发的是 " + dailyReply.Kind + "（预期 MyRoomUserInfoRequest）");

        // 刷新任务向服务器核对
        yield return DailySend(t, "进完再刷新任务核对", () => ὠὤὫὣὥὧὢὭὯὬὫ.ὦὥὡὢὩὡὩὣὯὩὩ(true, null, false), true);
        if (!DailyOk())
        {
            Got(t, "进了一次小屋；任务没刷新成功，没能核对计数");
            yield break;
        }
        var after = MissionRows(MissionMyRoomVisit);
        if (after.Count == 0)
        {
            Got(t, "进了一次小屋（今天的每日 / 每周任务里没找到「进入小屋」，条件 34）");
            yield break;
        }
        bool counted = after.Any(row => row.Done || visit.Any(old => old.Table.Id == row.Table.Id && row.Value > old.Value));
        if (counted) Got(t, "进了一次小屋，服务器已计数：" + string.Join("、", after.Select(row => row.Text).ToArray()));
        else if (DailyFlag("myroomScene", true))
        {
            // 后备（助手 0.6.0，未实机）：只拉数据服务器没计数，就和玩家点菜单「小屋」完全一样真的进一次小屋场景，几秒后关掉回大厅
            DailyLog(t.Name + "：只拉小屋数据服务器没计数（" + string.Join("、", after.Select(row => row.Text).ToArray()) + "），改为真的进一次小屋场景");
            yield return MyRoomSceneVisit(t);
            if (t.State == "fail") yield break;
            yield return DailySend(t, "进出小屋后再刷新任务核对", () => ὠὤὫὣὥὧὢὭὯὬὫ.ὦὥὡὢὩὡὩὣὯὩὩ(true, null, false), true);
            var again = DailyOk() ? MissionRows(MissionMyRoomVisit) : after;
            bool counted2 = again.Any(row => row.Done || visit.Any(old => old.Table.Id == row.Table.Id && row.Value > old.Value));
            if (counted2) Got(t, "真的进了一次小屋场景，服务器已计数：" + string.Join("、", again.Select(row => row.Text).ToArray()));
            else
            {
                t.State = "fail";
                t.Result = "拉数据、真的进小屋场景都做了，服务器仍没给任务计数（" + string.Join("、", again.Select(row => row.Text).ToArray()) + "）：看 daily.log，今天先手动进一次";
            }
        }
        else
        {
            t.State = "fail";
            t.Result = "请求成功但服务器没给任务计数（" + string.Join("、", after.Select(row => row.Text).ToArray()) + "）：终端选项「没计数时真的进小屋场景」关着；今天先手动进一次";
        }
        // 进小屋只拉了数据，大厅任务红点由游戏自己的刷新函数处理
        try { ὤὫὮὭὡὩὡὨὣὮὤ.ὨὩὮὭὦὮὡὤὩὢὮ(); } catch { }
    }

    // 与玩家点菜单「小屋」相同：MyRoomController.LoadMyRoomSceneAndOpenUI<MyRoomUI>(自己)（MenuUI.cs:3051-3057），
    // 等小屋界面打开、加载完（MyRoomController.Isloading = false）后停 3 秒，再按玩家点返回的路径关掉界面：
    // UIBase.CloseUI()（MyRoomUI 关闭时自己 UnloadMyRoomSceneAsync 卸场景、恢复菜单 BGM、刷新任务红点，MyRoomUI.cs:819-827），
    // CanCloseUI 不让关时用 CloseForceUI()。只能在大厅 / 野外做；任何一步超时就写失败，小屋没关上的提示玩家手动返回。
    IEnumerator MyRoomSceneVisit(DailyTask t)
    {
        if (GameFieldManager.ὥὤὫὥὫὦὩὮὬὬὬ == null) { t.State = "fail"; t.Result = "不在大厅 / 野外，没法真的进小屋；今天先手动进一次"; yield break; }
        if (ὣὮὭὭὪὬὧὨὩὭὫ.ὥὯὡὩὫὩὤὢὥὧὭ<MyRoomUI>() != null) { t.State = "fail"; t.Result = "小屋界面已经开着，助手不动它"; yield break; }
        long owner = ὩὣὦὮὡὬὦὮὦὭὢ.ὠὫὬὡὦὪὧὢὪὤὦ.OwnerIndex;
        try { MyRoomController.LoadMyRoomSceneAndOpenUI<MyRoomUI>(owner, null); }
        catch (Exception error) { t.State = "fail"; t.Result = "进小屋出错：" + error.Message; yield break; }
        float start = Time.realtimeSinceStartup;
        MyRoomUI ui = null;
        while (Time.realtimeSinceStartup - start < 40f)
        {
            ui = ὣὮὭὭὪὬὧὨὩὭὫ.ὥὯὡὩὫὩὤὢὥὧὭ<MyRoomUI>();
            if (ui != null && !MyRoomController.Isloading) break;
            yield return null;
        }
        if (ui == null || MyRoomController.Isloading) { t.State = "fail"; t.Result = "40 秒内小屋没加载完（看游戏画面，必要时手动返回大厅）"; yield break; }
        DailyLog(t.Name + "：小屋场景已打开，" + (int)(Time.realtimeSinceStartup - start) + " 秒；停 3 秒后关掉");
        yield return new WaitForSecondsRealtime(3f);
        try
        {
            ui = ὣὮὭὭὪὬὧὨὩὭὫ.ὥὯὡὩὫὩὤὢὥὧὭ<MyRoomUI>();
            if (ui != null)
            {
                if (ui.CanCloseUI()) ui.CloseUI();
                else ui.CloseForceUI(true);
            }
        }
        catch (Exception error) { DailyLog(t.Name + "：关小屋界面出错：" + error.Message); }
        start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < 20f)
        {
            bool open = false;
            try { open = ὣὮὭὭὪὬὧὨὩὭὫ.ὥὯὡὩὫὩὤὢὥὧὭ<MyRoomUI>() != null || SceneManager.GetSceneByName("MyRoom").isLoaded; } catch { }
            if (!open) break;
            yield return null;
        }
        bool still = false;
        try { still = ὣὮὭὭὪὬὧὨὩὭὫ.ὥὯὡὩὫὩὤὢὥὧὭ<MyRoomUI>() != null || SceneManager.GetSceneByName("MyRoom").isLoaded; } catch { }
        if (still) { t.State = "fail"; t.Result = "进了小屋，但 20 秒内没关回大厅：请在游戏里点返回"; yield break; }
        DailyLog(t.Name + "：已关掉小屋回到大厅");
    }

    void LogDailyMissions(DailyTask t)
    {
        try
        {
            var rows = MissionRows(-1).Where(row => row.Group == "每日" && row.Info != null).ToList();
            if (rows.Count == 0) return;
            DailyLog(t.Name + "：今天的每日任务 " + rows.Count + " 项——" + string.Join("；", rows.Select(row =>
                "「" + row.Title + "」条件 " + row.Table.ConditionType + " " + (row.Info.IsComplete ? "已领" : row.Value + "/" + row.Table.ConditionValue)).ToArray()));
        }
        catch (Exception error) { DailyLog(t.Name + "：列每日任务出错：" + error.Message); }
    }
}
