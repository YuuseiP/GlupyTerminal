using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Google.Protobuf;
using Newtonsoft.Json;
using Proto.Design.common;
using UnityEngine;

// 魂之盘数据表导出（助手 0.1.10）：把游戏自己的 15 张魂之盘数据表写成 captures/soulwager/game-tables/ib.json，给终端里的决策程序（runtime/soul）用。
// - 数据只来自这台电脑上正在运行的游戏，发布包里不带；游戏更新内容后，下次登录会自动换成新的。
// - 只读：用游戏自己的整表读取函数，不发请求、不改任何东西。登录完成、数据库载入后才读，每帧最多占几毫秒。
// - 断线或回到标题就丢掉读到一半的内容，重新登录后从头读。每次登录都读一遍，内容和上次一样就不重写文件。
// - 先写临时文件再换名，决策程序不会读到半份。旁边的 ib-info.json 记着内容哈希和客户端版本。
// - 格式：{ "表名": [ 每行一条，字段名和游戏里的一样，值为 0 / 空的字段也写出来 ] }，行的顺序就是表里的顺序。
public sealed partial class GearAssistant
{
    static readonly string[] SoulTableNames =
    {
        "IBSeasonTable", "IBUseSecStaminaSumTable", "IBPlayerBuffTable", "IBDefaultTable", "IBStageTable", "IBItemTagTable", "IBDungeonTable", "IBDeckTable",
        "IBUnitItemTable", "IBGroundItemTable", "IBEquipItemTable", "IBItemTable", "IBEffectTable", "IBTriggerTable", "IBEffectConfigTable",
    };
    const double SoulTableFrameMs = 3;
    const float SoulTableDelay = 3f, SoulTableRetry = 30f;

    sealed class SoulTableJob
    {
        public readonly StringBuilder Text = new StringBuilder("{", 1 << 21);
        public int Table, Rows, TableRows;   // 正在读第几张、一共几行、这一张几行
        public IEnumerator Row;
        public bool Saving;
        public volatile string Result;       // 写文件在后台线程做：null = 还没写完，"" = 好了，其他 = 失败原因
    }

    SoulTableJob soulTableJob;
    bool soulTablesReady;                    // 这次登录后已经核对过，文件和游戏里的一致
    string soulTableError = "";
    float nextSoulTable;
    static MethodInfo soulTableGetter;
    static readonly JsonFormatter SoulTableFormat = new JsonFormatter(new JsonFormatter.Settings(true));

    void TickSoulTables()
    {
        if (soulAuto == null || !SoulAutoOffered()) return;
        if (!gameReady || !LoggedIn())
        {
            soulTableJob = null;
            soulTablesReady = false;
            soulTableError = "";
            nextSoulTable = Time.realtimeSinceStartup + SoulTableDelay;
            return;
        }
        if (soulTablesReady || Time.realtimeSinceStartup < nextSoulTable) return;
        string problem = null;
        try
        {
            if (soulTableJob == null) soulTableJob = new SoulTableJob();
            if (soulTableJob.Saving) problem = soulTableJob.Result;
            else if (ReadSoulTables(soulTableJob, SoulTableFrameMs)) SaveSoulTables(soulTableJob);
        }
        catch (Exception error) { problem = (error is TargetInvocationException && error.InnerException != null ? error.InnerException : error).Message; }
        if (problem == null) return;
        soulTableJob = null;
        soulTablesReady = problem == "";
        if (problem != "" && problem != soulTableError) log.LogWarning("魂之盘数据表导出失败（稍后再试）：" + problem);
        soulTableError = problem;
        nextSoulTable = Time.realtimeSinceStartup + SoulTableRetry;
    }

    // 读到超时就先停，下一帧接着读；全部读完返回 true
    static bool ReadSoulTables(SoulTableJob job, double budget)
    {
        var clock = Stopwatch.StartNew();
        while (job.Table < SoulTableNames.Length)
        {
            string name = SoulTableNames[job.Table];
            if (job.Row == null)
            {
                job.Row = SoulTableRows(name);
                job.TableRows = 0;
                job.Text.Append(job.Table == 0 ? "\"" : ",\n\"").Append(name).Append("\":[");
            }
            while (job.Row.MoveNext())
            {
                if (job.TableRows++ > 0) job.Text.Append(",\n");
                job.Text.Append(SoulTableFormat.Format((IMessage)job.Row.Current));
                job.Rows++;
                if (clock.Elapsed.TotalMilliseconds >= budget) return false;
            }
            if (job.TableRows == 0) throw new InvalidDataException(name + " 是空的");
            job.Text.Append(']');
            job.Row = null;
            job.Table++;
        }
        job.Text.Append('}');
        return true;
    }

    // 用列表函数，不用按编号取的字典函数：有的表编号会重复（同一编号的几行是不同等级）
    static IEnumerator SoulTableRows(string name)
    {
        var manager = gamfs.Singleton<RawDataManager>.ὦὣὨὬὯὭὭὦὧὢὡ;
        if (soulTableGetter == null)
            foreach (var method in typeof(RawDataManager).GetMethods())
                if (method.Name == "GetTableList" && method.IsGenericMethodDefinition && method.GetParameters().Length == 4 && method.GetParameters()[2].ParameterType == typeof(string)) soulTableGetter = method;
        var type = typeof(IBItemTable).Assembly.GetType("Proto.Design.common." + name);
        if (manager == null || soulTableGetter == null || type == null) throw new MissingMemberException("游戏更新后找不到 " + name);
        var pars = soulTableGetter.GetParameters();
        var common = Enum.ToObject(pars[0].ParameterType, 0);   // 0 = common 库；不给排序的列，按表里原来的顺序
        return ((IEnumerable)soulTableGetter.MakeGenericMethod(type).Invoke(manager, new[] { common, name, null, Enum.ToObject(pars[3].ParameterType, 0) })).GetEnumerator();
    }

    void SaveSoulTables(SoulTableJob job)
    {
        string file = Path.Combine(soulHome, "game-tables", "ib.json");
        job.Saving = true;
        ThreadPool.QueueUserWorkItem(state =>
        {
            try
            {
                if (WriteSoulTables(file, job.Text.ToString(), job.Rows)) log.LogInfo("魂之盘数据表已导出（" + job.Rows + " 行）");
                job.Result = "";
            }
            catch (Exception error) { job.Result = error.Message; }
        });
    }

    // 内容和上次一样就不写，返回 false
    static bool WriteSoulTables(string file, string text, int rows)
    {
        string info = Path.Combine(Path.GetDirectoryName(file), "ib-info.json"), hash;
        var bytes = new UTF8Encoding(false).GetBytes(text);
        using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        if (File.Exists(file) && File.Exists(info) && new FileInfo(file).Length == bytes.Length)
        {
            try { if ((string)SoulAutoParse(File.ReadAllText(info))["hash"] == hash) return false; } catch (JsonException) { }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        WriteAtomic(file, text);
        WriteAtomic(info, J("hash", hash, "client", ClientLock.Sha256.Substring(0, 8), "rows", rows, "at", DateTime.UtcNow.ToString("o")).ToString(Formatting.None));
        return true;
    }
}
