// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.RpcClient;
using Bicep.RpcClient.Models;
using Microsoft.Build.Framework;
using MSBuildTask = Microsoft.Build.Utilities.Task;

namespace Azure.Bicep.MSBuild.Rpc;

/// <summary>
/// Compiles a set of files using a long-lived Bicep CLI JSON-RPC process, which avoids paying the Bicep CLI startup cost for every file.
/// </summary>
public abstract class BicepRpcCompileTaskBase : MSBuildTask, ICancelableTask
{
    private readonly CancellationTokenSource cancellationTokenSource = new();

    /// <summary>
    /// The files to compile. Each item must have the <c>OutputFile</c> metadata set to the full path of the file to write.
    /// </summary>
    [Required]
    public ITaskItem[] SourceFiles { get; set; } = [];

    /// <summary>
    /// The absolute path to the Bicep CLI executable.
    /// </summary>
    [Required]
    public string BicepPath { get; set; } = "";

    public bool BicepTreatInfoAsWarnings { get; set; } = false;

    /// <summary>
    /// Set if the Bicep CLI could not be used in JSON-RPC mode (for example, because the version is too old).
    /// In this case, no files are compiled, and the caller should compile them with the per-file tasks instead.
    /// </summary>
    [Output]
    public bool RequiresFallback { get; set; }

    protected abstract string FileExtension { get; }

    protected abstract string GetUnrecognizedFileExtensionMessage(string sourceFile);

    protected abstract Task<CompileResult> Compile(IBicepClient client, string sourceFile, CancellationToken cancellationToken);

    public void Cancel() => cancellationTokenSource.Cancel();

    public override bool Execute()
    {
        if (SourceFiles.Length == 0)
        {
            return true;
        }

        var buildEngine = (IBuildEngine4)BuildEngine;
        var sharedClient = SharedBicepClient.GetOrCreate(buildEngine, BicepPath);
        var cancellationToken = cancellationTokenSource.Token;

        // allow MSBuild to schedule other work on this node while we wait on the Bicep CLI
        buildEngine.Yield();
        try
        {
            // Execute must be synchronous; there is no synchronization context on MSBuild task threads, so blocking cannot deadlock
#pragma warning disable VSTHRD002
            return ExecuteAsync(sharedClient, cancellationToken).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            buildEngine.Reacquire();
        }
    }

    private async Task<bool> ExecuteAsync(SharedBicepClient sharedClient, CancellationToken cancellationToken)
    {
        await sharedClient.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                await sharedClient.GetClient(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // e.g. the Bicep CLI path is invalid, or the version doesn't support JSON-RPC
                Log.LogMessage(MessageImportance.Normal, $"Unable to start the Bicep CLI in JSON-RPC mode. Falling back to starting a Bicep CLI process per file. {exception.Message}");
                RequiresFallback = true;
                return true;
            }

            Log.LogMessage(MessageImportance.Low, $"Compiling {SourceFiles.Length} file(s) using the Bicep CLI in JSON-RPC mode.");

            var success = true;
            foreach (var item in SourceFiles)
            {
                success &= await CompileFile(sharedClient, item, cancellationToken).ConfigureAwait(false);
            }

            return success;
        }
        finally
        {
            sharedClient.Lock.Release();
        }
    }

    private async Task<bool> CompileFile(SharedBicepClient sharedClient, ITaskItem item, CancellationToken cancellationToken)
    {
        // both are absolute paths, so are unaffected by current directory changes while the task is yielded
        var sourceFile = item.GetMetadata("FullPath");
        var outputFile = item.GetMetadata("OutputFile");

        if (!sourceFile.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            Log.LogError(GetUnrecognizedFileExtensionMessage(sourceFile));
            return false;
        }

        if (string.IsNullOrEmpty(outputFile))
        {
            Log.LogError($"The OutputFile metadata is not set for \"{sourceFile}\".");
            return false;
        }

        CompileResult result;
        try
        {
            var client = await sharedClient.GetClient(cancellationToken).ConfigureAwait(false);
            result = await Compile(client, sourceFile, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // the RPC client surfaces an error response from the Bicep CLI as InvalidOperationException, whereas
            // ObjectDisposedException (which derives from it) means the connection is gone
            if (exception is InvalidOperationException and not ObjectDisposedException)
            {
                // the Bicep CLI returned an error for this request (e.g. the file could not be read)
                Log.LogError(exception.Message);
            }
            else
            {
                // the connection to the Bicep CLI failed - start a new process for subsequent files
                Log.LogError($"Failed to compile \"{sourceFile}\" using the Bicep CLI. {exception.Message}");
                sharedClient.Reset();
            }

            return false;
        }

        foreach (var diagnostic in result.Diagnostics)
        {
            LogDiagnostic(diagnostic);
        }

        if (result.Diagnostics.Any(IsError))
        {
            return false;
        }

        if (result.Output is null)
        {
            Log.LogError($"Failed to compile \"{sourceFile}\".");
            return false;
        }

        try
        {
            await File.WriteAllTextAsync(outputFile, result.Output, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.LogError($"Failed to write \"{outputFile}\". {exception.Message}");
            return false;
        }

        return true;
    }

    private static bool IsError(DiagnosticDefinition diagnostic)
        => string.Equals(diagnostic.Level, "Error", StringComparison.OrdinalIgnoreCase);

    private void LogDiagnostic(DiagnosticDefinition diagnostic)
    {
        var message = diagnostic.DocumentationUri is { } documentationUri ? $"{diagnostic.Message} [{documentationUri}]" : diagnostic.Message;
        var line = diagnostic.Range.Start.Line + 1;
        var column = diagnostic.Range.Start.Char + 1;

        var level = BicepDiagnosticParser.GetEffectiveCategory(diagnostic.Level, BicepTreatInfoAsWarnings);

        // end positions are omitted to match the output of the per-file tasks
        if (string.Equals(level, "Error", StringComparison.OrdinalIgnoreCase))
        {
            Log.LogError(null, diagnostic.Code, null, diagnostic.Source, line, column, 0, 0, "{0}", message);
        }
        else if (string.Equals(level, "Warning", StringComparison.OrdinalIgnoreCase))
        {
            Log.LogWarning(null, diagnostic.Code, null, diagnostic.Source, line, column, 0, 0, "{0}", message);
        }
        else
        {
            // matches how the per-file tasks log diagnostics that MSBuild doesn't recognize as errors or warnings
            Log.LogMessage(MessageImportance.Normal, "{0}", BicepDiagnosticParser.ReconstructDiagnostic($"{diagnostic.Source}({line},{column})", level, diagnostic.Code, message));
        }
    }

    protected record CompileResult(ImmutableArray<DiagnosticDefinition> Diagnostics, string? Output);
}
