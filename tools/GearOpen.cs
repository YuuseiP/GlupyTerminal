using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Proto.Design.common;
using Proto.Net;

// 终端「在游戏中打开」：终端写 captures/account/open-item.json {"instance": "<InvenIndex>"}，
// 助手在主线程轮询到后，用游戏自己的 UI 管理器把装备详情弹窗 EquipmentInfoPopupUI 打开（与背包里点装备相同：
// ShowUI<EquipmentInfoPopupUI>(回调)，回调里 SetEquipItemInfo(装备, 穿戴角色, 模式, null, 0, true)）。
// 混淆名（UI 管理器类、泛型 ShowUI）每次游戏更新都要用 tools/check-obf-names.ps1 核对。
public sealed partial class GearAssistant
{
    const string UIManagerType = "ὣὮὭὭὪὬὧὨὩὭὫ";
    const string UIShowMethod = "ὫὫὫὤὥὡὮὮὡὢὥ";

    string openPath;
    static EquipDBInfo openItem;

    void InitOpen(string folder)
    {
        openPath = Path.Combine(folder, "open-item.json");
    }

    // 3 秒轮询一次（与 PollOps 同一个节拍），只在游戏数据载入时执行
    void PollOpenItem(bool ready)
    {
        if (openPath == null || !File.Exists(openPath)) return;
        long index = 0;
        try
        {
            var data = JObject.Parse(File.ReadAllText(openPath));
            File.Delete(openPath);
            index = long.Parse((string)data["instance"] ?? data["instance"].ToString());
        }
        catch (Exception error)
        {
            log.LogWarning("在游戏中打开：请求文件读取失败：" + error.Message);
            try { File.Delete(openPath); } catch { }
            return;
        }
        if (!ready) { log.LogWarning("在游戏中打开：游戏数据未载入，忽略这次请求"); return; }
        var item = FindEquip(index);
        if (item == null) { log.LogWarning("在游戏中打开：背包里找不到装备 #" + index + "（快照可能过旧，先点一次手动快照）"); return; }
        try
        {
            openItem = item;
            var manager = AccountSnapshot.Client.GetType(UIManagerType, true);
            var show = manager.GetMethods(Any).Single(m => m.Name == UIShowMethod && m.IsGenericMethodDefinition && m.GetParameters().Length == 4)
                .MakeGenericMethod(typeof(EquipmentInfoPopupUI));
            var callback = Delegate.CreateDelegate(typeof(Action<EquipmentInfoPopupUI>),
                typeof(GearAssistant).GetMethod("OpenPopupReady", Any));
            show.Invoke(null, new object[] { callback, "", false, "" });
            log.LogInfo("在游戏中打开：已请求装备详情 #" + index + " " + item.InvenIndex);
        }
        catch (Exception error)
        {
            openItem = null;
            log.LogWarning("在游戏中打开失败（游戏更新后要核对混淆名）：" + error.Message);
        }
    }

    // 弹窗创建完成的回调（游戏主线程）
    static void OpenPopupReady(EquipmentInfoPopupUI ui)
    {
        try
        {
            var item = openItem;
            openItem = null;
            if (ui == null || item == null) return;
            var setter = typeof(EquipmentInfoPopupUI).GetMethods(Any).FirstOrDefault(m => m.Name == "SetEquipItemInfo" && m.GetParameters().Length == 6);
            if (setter == null) throw new MissingMethodException("EquipmentInfoPopupUI.SetEquipItemInfo（6 参）找不到，游戏更新后要核对");
            // 第三个参数是「用途」枚举，取 0（与背包点装备时的 None 相同）
            object mode = Enum.ToObject(setter.GetParameters()[2].ParameterType, 0);
            setter.Invoke(ui, new object[] { item, item.UseChar, mode, null, 0L, true });
            if (instance != null) instance.log.LogInfo("在游戏中打开：已填充装备 #" + item.InvenIndex);
        }
        catch (Exception error)
        {
            if (instance != null) instance.log.LogWarning("在游戏中打开：填充弹窗失败：" + error);
        }
    }
}
