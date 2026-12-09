using BenchmarkDotNet.Running;

// Run all benchmarks in this assembly, or select with --filter, e.g. --filter "*AlertRulesEngine*".
var summary = BenchmarkSwitcher.FromAssembly(typeof(SystemdServiceMonitor.Benchmarks.AlertRulesEngineBenchmarks).Assembly).Run(args);
