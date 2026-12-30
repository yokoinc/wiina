using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace IinaWindows.Interop
{
    /// <summary>
    /// Une seule fenêtre wiina par session : un second lancement transmet ses fichiers à la première, puis se termine.
    /// Si la première ne répond pas (elle se ferme, par exemple), le second lancement garde sa propre fenêtre.
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        private const int MaxMessage = 1 << 20;
        private const byte Accepted = 1;

        private readonly Mutex _mutex;
        private readonly string _pipeName;
        private readonly Action<string[]> _received;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        private SingleInstance(Mutex mutex, string pipeName, Action<string[]> received)
        {
            _mutex = mutex;
            _pipeName = pipeName;
            _received = received;
        }

        /// <summary>
        /// Renvoie vrai si ce lancement doit ouvrir une fenêtre, faux si ses fichiers ont été confiés à une autre.
        /// <paramref name="received"/> est appelée hors du thread de l'interface.
        /// </summary>
        public static bool TryStart(string[] files, Action<string[]> received, out SingleInstance instance, string name = "wiina")
        {
            instance = null;
            string pipeName = name + "-" + Environment.UserName + "-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;

            // Deux essais : la première fenêtre peut se fermer entre la vérification et l'envoi.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var mutex = new Mutex(false, @"Local\" + name, out bool created);
                    if (created)
                    {
                        instance = new SingleInstance(mutex, pipeName, received);
                        _ = Task.Run(instance.ListenAsync);
                        return true;
                    }
                    mutex.Dispose();
                }
                catch (UnauthorizedAccessException)
                {
                    return true;   // l'autre wiina tourne en administrateur : on ne peut pas lui parler
                }
                if (Send(pipeName, files)) return false;
            }
            return true;
        }

        private static bool Send(string pipeName, string[] files)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                return Task.Run(() => SendAsync(pipeName, files, timeout.Token)).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException || ex is TimeoutException || ex is OperationCanceledException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static async Task<bool> SendAsync(string pipeName, string[] files, CancellationToken token)
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                                                       PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(token);

            // Sans cet accord, Windows laisserait la fenêtre existante derrière les autres.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server)) AllowSetForegroundWindow(server);

            byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(files));
            await pipe.WriteAsync(BitConverter.GetBytes(body.Length), token);
            await pipe.WriteAsync(body, token);
            await pipe.FlushAsync(token);

            var answer = new byte[1];
            return await pipe.ReadAsync(answer, token) == 1 && answer[0] == Accepted;
        }

        private async Task ListenAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                                               PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(_stop.Token);

                    // Un client bloqué ne doit pas empêcher les suivants.
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));

                    var header = new byte[4];
                    await pipe.ReadExactlyAsync(header, timeout.Token);
                    int length = BitConverter.ToInt32(header, 0);
                    if (length < 0 || length > MaxMessage) continue;

                    var body = new byte[length];
                    await pipe.ReadExactlyAsync(body, timeout.Token);
                    var files = JsonSerializer.Deserialize<string[]>(body) ?? Array.Empty<string>();
                    if (_stop.IsCancellationRequested) return;

                    _received(files);
                    await pipe.WriteAsync(new[] { Accepted }, timeout.Token);
                    pipe.WaitForPipeDrain();
                }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is JsonException || ex is UnauthorizedAccessException)
                {
                    // Client parti ou message illisible : on attend le suivant (la pause évite de tourner à vide).
                    if (!_stop.IsCancellationRequested) await Task.Delay(50);
                }
            }
        }

        /// <summary>À appeler dès la fermeture : le prochain lancement ouvrira sa propre fenêtre.</summary>
        public void Dispose()
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
            _mutex.Dispose();
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(uint processId);
    }
}
