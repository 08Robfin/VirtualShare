using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace SharePrototype;

internal static class EngineSetup
{
    const string Url = "https://github.com/obsproject/obs-studio/releases/download/32.0.1/OBS-Studio-32.0.1-Windows-x64.zip";
    const string Hash = "BAA795D2DB56E54DECE38F20F8A00BA16A4B6192A0F35970AD844B6BD299A806";
    static readonly string[] Plugins = ["win-capture", "win-dshow", "obs-text", "image-source"];
    static string Cache => Path.Combine(StudioStorage.Root, "engine-32.0.1");
    internal static bool Valid(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return false;
        string core = Path.Combine(root, "bin/64bit/obs.dll");
        return File.Exists(core) && FileVersionInfo.GetVersionInfo(core).ProductVersion == "32.0.1"
            && File.Exists(Path.Combine(root,"bin/64bit/libobs-d3d11.dll"))
            && File.Exists(Path.Combine(root,"data/libobs/default.effect"))
            && Plugins.All(p => File.Exists(Path.Combine(root,"obs-plugins/64bit",p+".dll")));
    }
    internal static string? Find(string? preferred)
    {
        string?[] paths = [preferred, Environment.GetEnvironmentVariable("VIRTUAL_SHARE_OBS_ROOT"),
            Cache, Path.Combine(AppContext.BaseDirectory,"engine"),
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\OBS Studio","",null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\OBS Studio","",null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"obs-studio")];
        return paths.FirstOrDefault(Valid);
    }
    internal static async Task Download(IProgress<SetupProgress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(StudioStorage.Root);
        string temp = Cache + "-" + Guid.NewGuid().ToString("N");
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VirtualShare/0.1");
            using var response = await client.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var file = new FileStream(temp+".zip",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            byte[] buffer = new byte[131072];
            int percent = -1;
            while (await input.ReadAsync(buffer,token) is int count && count > 0)
            {
                if (file.Length + count > 184244942) throw new InvalidDataException("Unexpected capture package size.");
                await file.WriteAsync(buffer.AsMemory(0,count),token);
                int next = (int)(file.Length * 100 / 184244942);
                if (next != percent) progress.Report(new("Downloading OBS capture libraries…",percent = next));
            }
            file.Position = 0;
            if (Convert.ToHexString(await SHA256.HashDataAsync(file,token)) != Hash)
                throw new InvalidDataException("The capture download failed verification.");
            progress.Report(new("Preparing capture libraries…",null));
            file.Position = 0;
            using var archive = new ZipArchive(file,ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                string path = entry.FullName.Replace('\\','/');
                if (path.EndsWith('/') || path.Contains("..") || path.Contains(':')) continue;
                if (!(path.StartsWith("bin/64bit/") && path.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("data/libobs/")
                    || Plugins.Any(p => path == $"obs-plugins/64bit/{p}.dll" || path.StartsWith($"data/obs-plugins/{p}/"))
                    || path == "obs-plugins/64bit/winrt-capture.dll")) continue;
                string target = Path.Combine(temp,path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var stream = entry.Open();
                await using var destination = File.Create(target);
                await stream.CopyToAsync(destination,token);
            }
            if (!Valid(temp)) throw new InvalidDataException("Capture libraries are incomplete.");
            if (Directory.Exists(Cache)) Directory.Move(Cache,temp+"-old");
            Directory.Move(temp,Cache);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp,true); }
    }
}
