using System.Diagnostics;
using System.Text;
using PassMgr.AiShell;
using Xunit;

namespace PassMgr.Tests;

public sealed class PromptCompletionTests
{
    [Theory]
    [InlineData(AiShellKind.PowerShell)]
    [InlineData(AiShellKind.Bash)]
    public async Task PromptEmitsResultOrInterruptedMarkerWithOriginalExecutionId(AiShellKind shell)
    {
        var bash = Environment.GetEnvironmentVariable("PASSMGR_TEST_BASH");
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (shell == AiShellKind.Bash && OperatingSystem.IsWindows() && string.IsNullOrEmpty(bash)) return;
        if (shell == AiShellKind.PowerShell && !File.Exists(powershell)) return;

        var initialization = ShellCommandWrapper.CreateInitialization(shell, "pm1234abcd", "abc123",
            clearConsole: false, confirmAtPrompt: true);
        Assert.All(initialization, c => Assert.InRange((int)c, 32, 126));

        // Stub CDC I/O and simulate a stopped pipeline before it could store output.
        var script = shell == AiShellKind.PowerShell
            ? """
              $ErrorActionPreference='Stop'
              $ps=[PowerShell]::Create()
              try {
                  $ps.AddScript({
                      function prompt { 'original-prompt' }
                      INIT
                      function pm1234abcdsend {
                          [Console]::WriteLine("$($args[1]):$($args[0].Trim())")
                          $true
                      }
                      prompt
                  }).Invoke()
                  if ($ps.Streams.Error.Count -gt 0) { throw $ps.Streams.Error[0] }
                  $ps.Commands.Clear()
                  $started=[Threading.ManualResetEventSlim]::new()
                  $ps.Runspace.SessionStateProxy.SetVariable('testStarted',$started)
                  [void]$ps.AddScript({ INVOCATION })
                  $async=$ps.BeginInvoke()
                  if (!$started.Wait(5000)) { throw 'Long command did not start' }
                  $ps.Stop()
                  try { $null=$ps.EndInvoke($async) } catch [Management.Automation.PipelineStoppedException] {}
                  $ps.Commands.Clear()
                  $ps.Streams.Error.Clear()
                  $ps.AddScript({ prompt; prompt }).Invoke()
                  if ($ps.Streams.Error.Count -gt 0) { throw $ps.Streams.Error[0] }
              } finally { $ps.Dispose() }
              """
            : """
              set -e
              PROMPT_COMMAND='printf "original-prompt\n"'
              python3() { cat; }
              INIT
              pm1234abcdcdc() {
                  local data
                  data=$(cat)
                  if [[ -z $data ]]; then data=__PASSMGR_INTERRUPTED_AT_PROMPT__; fi
                  printf '%s:%s\n' "$1" "$data"
              }
              eval "$PROMPT_COMMAND"
              BASH_SIGNAL_INVOCATION
              eval "$PROMPT_COMMAND"
              _passmgr_id=def456
              eval "$PROMPT_COMMAND"
              eval "$PROMPT_COMMAND"
              """;
        script = script.Replace("INIT", initialization, StringComparison.Ordinal)
            .Replace("BASH_SIGNAL_INVOCATION", ShellCommandWrapper.CreateInvocation("pm1234abcd",
                "kill -s INT \"$BASHPID\"; echo should-not-run", "aaa111", false), StringComparison.Ordinal)
            .Replace("INVOCATION", ShellCommandWrapper.CreateInvocation("pm1234abcd",
                "$testStarted.Set(); Start-Sleep -Seconds 30", "def456", false), StringComparison.Ordinal);

        var start = new ProcessStartInfo(shell == AiShellKind.Bash ? bash ?? "bash" : powershell)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        if (shell == AiShellKind.PowerShell)
        {
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-EncodedCommand");
            start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }
        else start.ArgumentList.Add("-s");

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (shell == AiShellKind.Bash) await process.StandardInput.WriteLineAsync(script);
        process.StandardInput.Close();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Assert.True(process.ExitCode == 0, await stderr);
        var output = await stdout;
        Assert.Contains("abc123:PASSMGR_READY_abc123", output);
        Assert.Contains("def456:__PASSMGR_INTERRUPTED_AT_PROMPT__", output);
        Assert.Equal(1, output.Split("def456:", StringSplitOptions.None).Length - 1);
        Assert.Equal(shell == AiShellKind.Bash ? 4 : 3,
            output.Split("original-prompt", StringSplitOptions.None).Length - 1);
        if (shell == AiShellKind.Bash)
        {
            Assert.Contains("[exit code: 130]", output);
            Assert.DoesNotContain("should-not-run", output);
        }
    }
}
