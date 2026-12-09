using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodyPlus.DAL.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class CodingBattleReleaseChecks
{
    public static async Task RunAsync()
    {
        await CodingBattleIntegrationChecks.RunAsync();
        Model();
        await DisabledApplicationStartup();
        Console.WriteLine("Battle local release checks passed. No live provider requests or existing databases used.");
    }
    private sealed class NoDatabaseConnection : DbConnectionInterceptor
    {
        public int Attempts;
        public override InterceptionResult ConnectionOpening(DbConnection connection,ConnectionEventData eventData,InterceptionResult result)
        {Attempts++;throw new InvalidOperationException("No database access permitted in offline model check.");}
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,ConnectionEventData eventData,
            InterceptionResult result,CancellationToken token=default)
        {Attempts++;throw new InvalidOperationException("No database access permitted in offline model check.");}
    }
    private static void Model()
    {
        var guard=new NoDatabaseConnection();
        using var context=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=127.0.0.1,1;Database=CodyBattle_Phase4_NoConnection;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=1")
            .AddInterceptors(guard).Options);
        var migrations=context.Database.GetMigrations().ToArray();
        CodingBattleIntegrationChecks.Check(migrations.Length==14&&!context.Database.HasPendingModelChanges()&&guard.Attempts==0,
            "SQL Server model matches fourteen-migration snapshot without opening a database connection");
        CodingBattleIntegrationChecks.Check(!context.Model.GetEntityTypes().Any(t=>t.Name.Contains("CodingBattle",StringComparison.Ordinal)),
            "Battle adds no entity, persistence or EF migration");
    }
    private static string FindApplication()
    {
        foreach(var start in new[]{Environment.CurrentDirectory,AppContext.BaseDirectory})
            for(var directory=new DirectoryInfo(start);directory is not null;directory=directory.Parent)
            {
                var path=Path.Combine(directory.FullName,"CodyPlus.PL","bin","Release","net10.0","CodyPlus.PL.dll");
                if(File.Exists(path))return path;
            }
        throw new InvalidOperationException("Release application assembly not found.");
    }
    private static async Task DisabledApplicationStartup()
    {
        var directory=Directory.CreateTempSubdirectory("CodyBattle-Phase4-Startup-");
        var content=Directory.CreateDirectory(Path.Combine(directory.FullName,"app")).FullName;
        var url=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output=new ConcurrentQueue<string>();
        var start=new ProcessStartInfo
        {
            FileName=OperatingSystem.IsWindows()?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet","dotnet.exe"):"dotnet",
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=content
        };
        start.ArgumentList.Add(FindApplication());start.ArgumentList.Add("--contentRoot");start.ArgumentList.Add(content);
        start.ArgumentList.Add("--urls");start.ArgumentList.Add("http://127.0.0.1:0");
        // Do not inherit connection strings, credentials, startup hooks or secret configuration from this process.
        start.Environment.Clear();
        foreach(var key in new[]{"SystemRoot","SystemDrive","PATH","TEMP","TMP","USERPROFILE","LOCALAPPDATA"})
            if(Environment.GetEnvironmentVariable(key) is { } value)start.Environment[key]=value;
        var configuration=new Dictionary<string,string>
        {
            ["ASPNETCORE_ENVIRONMENT"]="Testing",["DOTNET_ENVIRONMENT"]="Testing",
            ["IdentitySeed__Enabled"]="false",["StageSeed__Enabled"]="false",
            ["ConnectionStrings__DefaultConnection"]="Server=127.0.0.1,1;Database=CodyBattle_Phase4_NoConnection;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=1",
            ["Jwt__Key"]=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),["Jwt__Issuer"]="BattleStartupChecks",["Jwt__Audience"]="BattleStartupChecks",
            ["EmailConfirmation__PublicBaseUrl"]="https://example.invalid",["EmailSettings__SmtpServer"]="smtp.example.invalid",
            ["EmailSettings__Port"]="587",["EmailSettings__SenderEmail"]="example@example.invalid",["EmailSettings__SenderName"]="Example",
            ["EmailSettings__AppPassword"]="fixture-only-not-a-credential",
            ["Logging__LogLevel__Default"]="Information"
        };
        foreach(var (key,value) in configuration)start.Environment[key]=value;
        using var process=new Process{StartInfo=start,EnableRaisingEvents=true};
        void Capture(object sender,DataReceivedEventArgs args)
        {
            if(args.Data is not { } line)return;
            output.Enqueue(line);
            var match=Regex.Match(line,@"Now listening on: (http://127\.0\.0\.1:\d+)");
            if(match.Success)url.TrySetResult(match.Groups[1].Value);
        }
        process.OutputDataReceived+=Capture;process.ErrorDataReceived+=Capture;
        try
        {
            process.Start();process.BeginOutputReadLine();process.BeginErrorReadLine();
            var exited=process.WaitForExitAsync();
            if(await Task.WhenAny(url.Task,exited,Task.Delay(TimeSpan.FromSeconds(25)))!=url.Task)
                throw new InvalidOperationException("Normal application failed to start with isolated dummy configuration. No database connection was requested by this test.");
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(await url.Task),Timeout=TimeSpan.FromSeconds(15)};
            using var document=await http.GetAsync("/openapi/v1.json");
            CodingBattleIntegrationChecks.Check(document.StatusCode==HttpStatusCode.OK,"normal Release application starts with Battle disabled by default");
            using var json=JsonDocument.Parse(await document.Content.ReadAsStringAsync());
            CodingBattleIntegrationChecks.Check(json.RootElement.GetProperty("paths").TryGetProperty("/api/certificates/me",out _)
                &&json.RootElement.GetProperty("paths").TryGetProperty("/api/admin/dashboard",out _),"normal application retains Certificate and Admin routes");
            using var disabled=await http.PostAsync("/hubs/coding-battle/negotiate?negotiateVersion=1",null);
            CodingBattleIntegrationChecks.Check(disabled.StatusCode==HttpStatusCode.NotFound,"normal application exposes no disabled Battle transport");
            using var protectedRoute=await http.GetAsync("/api/certificates/me");
            CodingBattleIntegrationChecks.Check(protectedRoute.StatusCode==HttpStatusCode.Unauthorized,"normal startup preserves anonymous authentication rejection without SQL access");
            CodingBattleIntegrationChecks.Check(!output.Any(line=>line.Contains("Microsoft.EntityFrameworkCore.Database.Command",StringComparison.Ordinal)
                ||line.Contains("Executed DbCommand",StringComparison.Ordinal)),"disabled startup emits no database command");
        }
        finally
        {
            if(process.Id!=0&&!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            process.OutputDataReceived-=Capture;process.ErrorDataReceived-=Capture;
            // Only the unique directory returned by CreateTempSubdirectory belongs to this test.
            if(!directory.FullName.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)
                ||!directory.Name.StartsWith("CodyBattle-Phase4-Startup-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe test cleanup target.");
            directory.Delete(recursive:true);
        }
    }
}

