using BenchmarkDotNet.Running;

// Run all:      dotnet run -c Release --project benchmarks/Egap.Pdf.Benchmarks -- --filter "*"
// Run a class:  dotnet run -c Release --project benchmarks/Egap.Pdf.Benchmarks -- --filter "*Open*"
// A DjVu book:  dotnet run -c Release --project benchmarks/Egap.Pdf.Benchmarks -- --filter "*DjVu*"
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
