using System.Text;
using FocusGuard.Application.Web;
using FocusGuard.NativeHost;

// stdout é exclusivo do protocolo; diagnóstico em UTF-8 no stderr (independe da página de código do console).
using var log = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };

// O navegador passa a origem da extensão (chrome-extension://<id>/) como primeiro argumento; a
// restrição de quem pode iniciar o host é feita pelo allowed_origins do manifesto do host.
var origin = args.FirstOrDefault(a => a.StartsWith("chrome-extension://", StringComparison.Ordinal)) ?? "(desconhecida)";
log.WriteLine($"[FocusGuard.NativeHost] Iniciado pela extensão {origin}.");

using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
using var relay = new NativeHostRelay(input, output, WebProtocol.PipeName, log, TimeSpan.FromSeconds(3));
return await relay.RunAsync();
