using System;
using System.Windows.Forms;

namespace UfeiPos
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();

#if ROLE_KITCHEN
            string rolePath = "/kitchen";
            string appTitle = "Ufei Food: Кухня";
#elif ROLE_QUEUE
            string rolePath = "/queue";
            string appTitle = "Ufei Food: Очередь";
#elif ROLE_COURIER
            string rolePath = "/courier";
            string appTitle = "Ufei Food: Курьер";
#elif ROLE_CLIENT
            string rolePath = "/app";
            string appTitle = "Ufei Food: Меню";
#else
            string rolePath = "/pos";
            string appTitle = "Ufei Food: Касса";
#endif

            Application.Run(new MainForm(rolePath, appTitle));
        }
    }
}
