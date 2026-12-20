global using Parking.Contracts;
global using Parking.Logic.World;
global using System.Drawing.Drawing2D;
namespace Parking.WinForms;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
