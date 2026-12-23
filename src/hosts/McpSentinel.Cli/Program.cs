using McpSentinel.Cli;

// `sentinel` — MCP TestLab command-line interface (docs/ARCHITECTURE.md §12).
Console.OutputEncoding = System.Text.Encoding.UTF8;
return await SentinelCli.InvokeAsync(args, Console.Out, Console.Error);
