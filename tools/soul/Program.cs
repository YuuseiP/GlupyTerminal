using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace SoulDecide;

// 命令行入口：
//   soul-decide <数据表目录> serve            常驻：一行 JSON 进，一行 JSON 出
//   soul-decide <数据表目录> decide [文件]     只算一次；不写文件就读标准输入
//   soul-decide <数据表目录> verify <文件>     拿记录下来的战斗逐场核对引擎
//   soul-decide <数据表目录> play <大关> <种子> [存放文件夹]   用模拟商店走一整局，每一步都查合法性
// 用几个线程：环境变量 SOUL_THREADS；不写时用一半的核心，最多 6 个。
public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法：soul-decide <数据表目录> serve | decide [文件] | verify <文件> | play <大关> <种子> [文件夹]");
            return 2;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("进程崩溃：" + e.ExceptionObject);
        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch { }

        try
        {
            Tables.Load(args[0]);
            Game.SetThreads(Environment.GetEnvironmentVariable("SOUL_THREADS"));
            Game.Init(Path.Combine(args[0], "..", "own.txt"));
            Brain.Init();
            Game.LoadPolicies();
        }
        catch (Exception e)
        {
            Log("启动失败：" + e);
            return 3;
        }

        switch (args[1])
        {
            case "serve":
                return Serve();
            case "decide":
                string reply = Game.DecideOne(args.Length > 2 ? File.ReadAllText(args[2]) : Console.In.ReadToEnd());
                Console.Out.WriteLine(reply);
                return reply.Contains("\"ok\":true") ? 0 : 1;
            case "verify":
                return Check.Verify(args[2]);
            case "play":
                return Check.Play(int.Parse(args[2]), int.Parse(args[3]), args.Length > 4 ? args[4] : null);
            default:
                Console.Error.WriteLine("没有这个命令：" + args[1]);
                return 2;
        }
    }

    static int Serve()
    {
        string line;
        while ((line = Console.In.ReadLine()) != null)
        {
            if (line.Trim() == "")
                continue;
            Console.Out.WriteLine(Game.DecideOne(line));
            Console.Out.Flush();
        }
        Log("标准输入已关闭，正常退出");
        return 0;
    }

    public static void Log(string text)
    {
        Console.Error.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + text);
        Console.Error.Flush();
    }
}

public static partial class Game
{
    public static readonly ParallelOptions Par = new ParallelOptions();

    public static void SetThreads(string text)
    {
        int cores = Environment.ProcessorCount;
        int n = int.TryParse(text, out int v) && v > 0 ? Math.Min(v, cores) : Math.Clamp(cores / 2, 1, 6);
        Par.MaxDegreeOfParallelism = n;
    }
}
