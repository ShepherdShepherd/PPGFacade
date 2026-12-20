using System;
using System.IO;

namespace PPGModCompiler;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--selftest")
        {
            return SelfTest.Run();
        }

        if (args.Length == 1 && args[0] == "--version")
        {
            Console.WriteLine("PPGFacade 0.1.0-beta.2");
            return 0;
        }

        var gamePid = 0;
        if (args.Length > 0 && !int.TryParse(args[0], out gamePid))
        {
            gamePid = 0;
        }

        using var app = new CompilerApp(gamePid);
        return app.Run();
    }
}
