using System;
using System.IO;
using System.Windows.Forms;

namespace UfeiPos
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            ApplicationConfiguration.Initialize();

            string procPath = Environment.ProcessPath ?? AppDomain.CurrentDomain.FriendlyName;
            string fileName = Path.GetFileNameWithoutExtension(procPath).ToLowerInvariant();
            string argStr = string.Join(" ", args).ToLowerInvariant();
            string combined = fileName + " " + argStr;

            string rolePath = "/pos";
            string title = "Ufei Food POS — Касса";

            if (combined.Contains("kitchen"))
            {
                rolePath = "/kitchen";
                title = "Ufei Food POS — Кухня";
            }
            else if (combined.Contains("queue"))
            {
                rolePath = "/queue";
                title = "Ufei Food POS — Очередь";
            }
            else if (combined.Contains("courier"))
            {
                rolePath = "/courier";
                title = "Ufei Food POS — Курьер";
            }
            else if (combined.Contains("client"))
            {
                rolePath = "/app";
                title = "Ufei Food — Меню покупателя";
            }

            Application.Run(new MainForm(rolePath, title));
        }
    }
}
