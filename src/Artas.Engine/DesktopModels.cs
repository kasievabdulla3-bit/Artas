using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Execution.Models;
using Artas.AI.Runtime;

namespace Artas.Engine;

// Manual downloads always contain a single artifact. Reconfiguring the inference
// provider during a transfer must not add another download to the request.
internal sealed class DesktopModels(HardwareSnapshot hardware, LocalModelInventorySnapshot initial,
    string directory, string dataDirectory, PinnedModelDownloadService router) : IDisposable
{
    internal sealed record DeviceScanResult(IReadOnlyCollection<string> Directories, bool StoppedEarly, bool LimitHit);
    private IReadOnlyList<LocalModelInfo> installed = initial.Models;
    private readonly HashSet<string> directories = new(initial.Models.Select(m=>Path.GetDirectoryName(m.Path)!).Append(directory));
    private CancellationTokenSource? scanning;
    private volatile string runtime = "";
    private long runtimeDownloaded, runtimeTotal;
    internal long RuntimeDownloaded => Interlocked.Read(ref runtimeDownloaded);
    internal long RuntimeTotal => Interlocked.Read(ref runtimeTotal);
    internal string RuntimeMessage => runtime;
    internal bool RuntimeReady { get; private set; }
    private bool lastScanAttempted;
    private bool lastScanCompleted;
    private bool lastScanStoppedEarly;
    private bool lastScanTimedOut;
    private bool lastScanCancelled;
    private bool lastScanLimitHit;
    private bool lastScanPotentiallyIncomplete;
    private int lastScanDirectoryCount;
    private int lastScanModelCount;
    private string IndexPath => Path.Combine(dataDirectory,"desktop-model-folders.json");
    private bool loaded;

    public async Task PrepareRuntimeAsync(LlamaRuntimeInstaller installer,string bin)
    {
        if (string.IsNullOrWhiteSpace(bin)) return;
        try
        {
            var exe = Path.Combine(bin,OperatingSystem.IsWindows()?"llama-server.exe":"llama-server");
            if (File.Exists(exe)) { RuntimeReady = true; runtime="llama.cpp установлен"; return; }
            runtime="Установка llama.cpp…";
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
            var result=await installer.EnsureInstalledAsync(bin,bin.Contains("vulkan",StringComparison.OrdinalIgnoreCase),
                Path.Combine(dataDirectory,"runtime-download"),timeout.Token, (done, total) =>
                {
                    Interlocked.Exchange(ref runtimeTotal, total);
                    Interlocked.Exchange(ref runtimeDownloaded, done);
                }).ConfigureAwait(false);
            RuntimeReady = result.Success;
            runtime=result.Success?"llama.cpp установлен":result.Message;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){runtime="Установка llama.cpp прервана. Проверьте подключение.";}
    }

    internal static string Fit(PinnedModelArtifact a,HardwareSnapshot h)
    {
        var mb=a.SizeBytes/1048576d;
        var host=Math.Max(0,(h.RamAvailableMb ?? h.RamTotalMb)-2500)*.82;
        var gpu=h.GpuPressure ? 0 : h.TotalVramMb*.72;
        if(h.RamTotalMb<a.InstallMinRamMb || h.RamTotalMb+h.TotalVramMb<a.InstallMinCombinedMb || mb>host+gpu)return "low";
        return mb<=h.TotalVramMb*.72&&!h.GpuPressure ? "gpu":gpu>0?"mixed":"ram";
    }

    private static DeviceScanResult FindDirectories(CancellationToken ct) => FindDirectories(DefaultScanRoots(), ct);

    private static IEnumerable<string> DefaultScanRoots()
    {
        return OperatingSystem.IsWindows()
            ? DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.Name)
            : new[]{"/"};
    }

    internal static DeviceScanResult FindDirectories(IEnumerable<string> scanRoots, CancellationToken ct)
    {
        const int maxVisitedDirectories = 20000;
        const int maxEntriesPerDirectory = 2000;
        const int maxDepth = 8;
        const int maxCandidateDirectories = 512;
        var found = new HashSet<string>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        var todo = new Stack<(string Path,int Depth)>(scanRoots.Where(root=>!string.IsNullOrWhiteSpace(root)).Select(root=>(Path.GetFullPath(root),0)));
        var visited=0;
        var stoppedEarly=false;
        var limitHit=false;
        try
        {
            while(todo.TryPop(out var item))
        {
            ct.ThrowIfCancellationRequested();
            if(visited++>=maxVisitedDirectories || found.Count>=maxCandidateDirectories){limitHit=true;break;}
            var (folder,depth)=item;
            if(!OperatingSystem.IsWindows() && folder is "/proc" or "/sys" or "/dev" or "/run" or "/boot")continue;
            try {
                var entries=0;
                foreach(var entry in Directory.EnumerateFileSystemEntries(folder,"*",new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System,RecurseSubdirectories=false}))
                {
                    ct.ThrowIfCancellationRequested();
                    if(entries++>=maxEntriesPerDirectory){limitHit=true;break;}
                    FileAttributes attributes;
                    try{attributes=File.GetAttributes(entry);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){continue;}
                    if((attributes&FileAttributes.ReparsePoint)!=0)continue;
                    if((attributes&FileAttributes.Directory)!=0)
                    {
                        if(depth<maxDepth)todo.Push((entry,depth+1)); else limitHit=true;
                    }
                    else if(entry.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(folder);
                        break;
                    }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { }
        }
        }
        catch(OperationCanceledException)
        {
            stoppedEarly=true;
        }

        return new DeviceScanResult(found,stoppedEarly,limitHit);
    }

    public async Task<object> ListAsync(bool scan=false, string? folder=null)
    {
        if(scanning is not null) return Snapshot();
        using var cts = new CancellationTokenSource();
        scanning=cts;
        try{
            if(!loaded){
                loaded=true;
                try{
                    if(File.Exists(IndexPath)&&new FileInfo(IndexPath).Length<100000)
                    foreach(var d in System.Text.Json.JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(IndexPath))??[])
                        if(Path.IsPathFullyQualified(d) && !d.StartsWith(@"\\",StringComparison.Ordinal))directories.Add(d);
                }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){}
            }
            if(folder is not null)directories.Add(folder);
            DeviceScanResult? scanResult=null;
            if(scan)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try{scanResult=await Task.Run(()=>FindDirectories(timeout.Token),timeout.Token);directories.UnionWith(scanResult.Directories);}
                catch(OperationCanceledException)when(!cts.IsCancellationRequested){scanResult=new DeviceScanResult([],true,false);}
            }
            if(scanResult is not null)
            {
                lastScanAttempted=true;
                lastScanStoppedEarly=scanResult.StoppedEarly;
                lastScanTimedOut=scanResult.StoppedEarly && !cts.IsCancellationRequested;
                lastScanCancelled=scanResult.StoppedEarly && cts.IsCancellationRequested;
                lastScanLimitHit=scanResult.LimitHit;
                lastScanCompleted=!scanResult.StoppedEarly;
                lastScanPotentiallyIncomplete=scanResult.StoppedEarly || scanResult.LimitHit;
                lastScanDirectoryCount=scanResult.Directories.Count;
                lastScanModelCount=0;
            }
            var dirs=directories.ToArray();
            installed=await Task.Run(()=>GgufModelInventory.DiscoverAsync(dirs,cts.Token),cts.Token);
            if(scanResult is not null)
            {
                lastScanModelCount=installed.Count(model=>!model.Incomplete);
            }
            if(scan||folder is not null){
                Directory.CreateDirectory(dataDirectory);
                await File.WriteAllTextAsync(IndexPath,System.Text.Json.JsonSerializer.Serialize(installed.Select(m=>Path.GetDirectoryName(m.Path)).Distinct()));
            }
        }finally{scanning=null;}
        return Snapshot();
    }
    public object Snapshot(){
        var status=router.Snapshot;
        var recommended=PinnedModelCatalog.RecommendedArtifact(hardware);
        return new {
            hardware.RamTotalMb,hardware.TotalVramMb,runtime,scanning=scanning is not null,scanBounded=true,scanMaxSeconds=30,scanMaxDepth=8,scanMaxVisitedDirectories=20000,
            lastScanAttempted,lastScanCompleted,lastScanStoppedEarly,lastScanTimedOut,lastScanCancelled,lastScanLimitHit,lastScanPotentiallyIncomplete,lastScanDirectoryCount,lastScanModelCount,
            recommended=recommended.ParamsB<2?PinnedModelCatalog.Qwen2B.Id:recommended.Id,
            download=new{status.ModelId,status.Message,status.DownloadedBytes,status.TotalBytes,status=router.Downloading ? "Running" : status.Status.ToString()},
            installed=installed.Where(m=>!m.Incomplete).Select(m=>new{m.Path,m.Name,m.SizeMb,m.ParamsB,m.CatalogId}),
            catalog=PinnedModelCatalog.All.Where(m=>m.ParamsB>=2).Select(a=>new{a.Id,a.Name,a.FileName,a.ParamsB,a.Purpose,a.SizeBytes,fit=Fit(a,hardware)})
        };
    }
    public object Download(string id){
        var selected=PinnedModelCatalog.All.Single(a=>a.Id==id && a.ParamsB>=2);
        if(router.ReadyModels().Any(item=>item.Artifact.Id==selected.Id))return Snapshot();
        if(router.Downloading)throw new InvalidOperationException("Сначала завершите текущую загрузку.");
        if(!router.EnsureArtifactStarted(selected.Id,userInitiated:true))throw new InvalidOperationException("Не удалось начать загрузку.");
        return Snapshot();
    }
    public void Cancel(bool scan){if(scan)scanning?.Cancel();else router.Cancel();}
    public void Dispose(){scanning?.Cancel();}
}
