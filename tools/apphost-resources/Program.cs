// apphost-resources <app.exe> <app.dll>: what HostWriter.CreateAppHost does on Windows (ResourceUpdater
// .AddResourcesFromPEImage) — the SDK skips it elsewhere, which leaves a Linux-built openhw.exe without its icon and
// version info.
using Microsoft.NET.HostModel;

if (args.Length != 2 || !File.Exists(args[0]) || !File.Exists(args[1]))
{
    Console.Error.WriteLine("usage: apphost-resources <app.exe> <app.dll>");
    return 2;
}
using (var updater = new ResourceUpdater(args[0]))
{
    updater.AddResourcesFromPEImage(args[1]);
    updater.Update();
}
Console.WriteLine($"{Path.GetFileName(args[0])}: resources from {Path.GetFileName(args[1])}");
return 0;
