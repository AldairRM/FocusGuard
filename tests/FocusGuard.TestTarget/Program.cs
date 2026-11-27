// Alvo descartável: fica aberto até ser encerrado. Use-o para testar bloqueios sem arriscar
// dados de aplicativos reais. Argumento opcional: tempo máximo de vida em segundos.
var lifetime = args.Length > 0 && int.TryParse(args[0], out var seconds) ? TimeSpan.FromSeconds(seconds) : Timeout.InfiniteTimeSpan;

Console.Title = "FocusGuard - alvo de teste";
Console.WriteLine($"Alvo de teste do FocusGuard em execução (PID {Environment.ProcessId}).");
Console.WriteLine(Environment.ProcessPath);
Console.WriteLine("Feche esta janela para sair, ou inicie uma sessão no FocusGuard para vê-la ser encerrada.");

await Task.Delay(lifetime);
