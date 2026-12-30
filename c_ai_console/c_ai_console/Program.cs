using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace c_ai_console
{
    internal class Program
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;     // 讓 emoji、中文正確顯示（輸入沿用系統預設編碼）
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try
            {
                RunAsync(args).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                WriteColor(ConsoleColor.Red, "錯誤: " + ex.Message);
                return 1;
            }
        }

        static async Task RunAsync(string[] args)
        {
            string botId = args.Length > 0 ? args[0] : "erpkm0903";

            using (var client = new GaiAgentClient(botId: botId))
            {
                Console.Write("以 Windows 身分登入 C.ai ... ");
                await client.LoginAsync();
                WriteColor(ConsoleColor.Green, "成功，使用者: " + client.UserName);

                var choices = new List<string>();
                await NewConversationAsync(client, choices);
                PrintHelp();
                while (true)
                {
                    Console.WriteLine();
                    WriteColor(ConsoleColor.Cyan, client.UserName + " > ", newLine: false);
                    string input = Console.ReadLine();
                    if (input == null) break;
                    input = input.Trim();
                    if (input.Length == 0) continue;

                    if (input.Equals("/exit", StringComparison.OrdinalIgnoreCase) || input.Equals("/quit", StringComparison.OrdinalIgnoreCase))
                        break;
                    if (input.Equals("/help", StringComparison.OrdinalIgnoreCase)) { PrintHelp(); continue; }
                    if (input.Equals("/new", StringComparison.OrdinalIgnoreCase))
                    {
                        choices.Clear();
                        await NewConversationAsync(client, choices);
                        continue;
                    }

                    // 輸入編號 = 點選上一則回覆中的選項
                    int n;
                    if (int.TryParse(input, out n) && n >= 1 && n <= choices.Count)
                    {
                        input = choices[n - 1];
                        WriteColor(ConsoleColor.DarkGray, "  (送出: " + input + ")");
                    }

                    choices.Clear();
                    try
                    {
                        bool typingShown = false;
                        await client.AskAsync(input, a =>
                        {
                            if (a.Type == "typing")
                            {
                                if (!typingShown) { WriteColor(ConsoleColor.DarkGray, "  " + client.BotName + " 輸入中..."); typingShown = true; }
                                return;
                            }
                            if (a.Type != "message") return;
                            typingShown = false;
                            PrintBotMessage(client.BotName, a, choices);
                        });
                    }
                    catch (Exception ex)
                    {
                        WriteColor(ConsoleColor.Red, "  發生錯誤: " + ex.Message);
                    }
                }
            }
        }

        static async Task NewConversationAsync(GaiAgentClient client, List<string> choices)
        {
            string title = "Console " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            BotActivity greeting = null;
            await client.StartConversationAsync(title, a => greeting = a);
            WriteColor(ConsoleColor.Green, "已連線到「" + client.BotName + "」，新對話: " + title);
            if (greeting != null) PrintBotMessage(client.BotName, greeting, choices);
        }

        static void PrintBotMessage(string botName, BotActivity a, List<string> choices)
        {
            Console.WriteLine();
            WriteColor(ConsoleColor.Yellow, botName + ":");
            if (!string.IsNullOrEmpty(a.Text)) Console.WriteLine(FormatAnswer(a.Text));

            // 卡片中的可點選問題 + 建議按鈕 → 統一編號
            var opts = a.Choices.Concat(a.SuggestedActions).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (opts.Count > 0)
            {
                WriteColor(ConsoleColor.DarkCyan, "  可輸入編號選擇:");
                foreach (var o in opts)
                {
                    choices.Add(o);
                    WriteColor(ConsoleColor.DarkCyan, "   [" + choices.Count + "] " + o);
                }
            }
        }

        /// <summary>「資料來源」之後是引用原文（網頁版是收合的），只保留來源檔名。</summary>
        static string FormatAnswer(string text)
        {
            int idx = text.IndexOf("\n資料來源", StringComparison.Ordinal);
            if (idx < 0) return text;
            var sources = text.Substring(idx)
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("📄"))
                .Distinct();
            return text.Substring(0, idx).TrimEnd() + Environment.NewLine +
                   "資料來源: " + string.Join("、", sources);
        }

        static void PrintHelp()
        {
            WriteColor(ConsoleColor.DarkGray,
                "輸入問題後按 Enter 送出。指令: /new 開新對話、/help 說明、/exit 離開；輸入編號可選擇回覆中的選項。");
        }

        static void WriteColor(ConsoleColor color, string text, bool newLine = true)
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            if (newLine) Console.WriteLine(text); else Console.Write(text);
            Console.ForegroundColor = old;
        }
    }
}
