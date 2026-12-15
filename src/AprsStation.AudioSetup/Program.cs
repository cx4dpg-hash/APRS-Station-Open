using AprsStation.Core.Audio;
using AprsStation.Core.Generation;
using AprsStation.Core.Model;
using AprsStation.Core.Radio;
using AprsStation.Core.Storage;
using AprsStation.Core.Tx;

namespace AprsStation.AudioSetup;

internal static class Program
{
    // Version candidata del asistente de desarrollo: pantalla «Audio» sobre un perfil (la pantalla «Radio y PTT» vive ahora en la aplicacion principal, con su tema, boton Radio) (por defecto uno FICTICIO nuevo,
    // que no se guarda hasta pulsar «Guardar»).
    //   AprsStation.AudioSetup.exe [--screen audio] [--profile id] [--home carpeta]
    // No abre dispositivos de audio ni puertos COM, no inicializa ASIO al arrancar, no acciona PTT y no emite nada.
    // «Detectar canales ASIO» inicializa el driver SOLO tras la advertencia y la confirmacion del usuario.
    //
    // TX: el unico TxController del proceso es la autoridad. Hoy su transporte (AppTxTransport) usa destinos SIMULADOS: la interfaz lo indica y
    // nada se transmite. Al iniciar siempre arranca deshabilitado. Dire Wolf solo recibe (ver DirewolfConfigGenerator).
    [STAThread]
    private static int Main(string[] args)
    {
        string id = "ficticio-rx", screen = "audio"; string? home = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--profile" && i + 1 < args.Length) id = args[++i];
            else if (args[i] == "--home" && i + 1 < args.Length) home = args[++i];
            else if (args[i] == "--screen" && i + 1 < args.Length) screen = args[++i];
            else { MessageBox.Show("Uso: AprsStation.AudioSetup [--screen audio] [--profile id] [--home carpeta]", "APRS Station"); return 2; }
        }
        if (!AprsStation.Core.Validation.ProfileValidator.IsValidId(id) || screen != "audio") { MessageBox.Show("Argumentos inválidos.", "APRS Station"); return 2; }

        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            var paths = home != null ? new AppPaths(home) : AppPaths.Default();
            var store = new ProfileStore(paths);
            var load = store.ListIds().Contains(id) ? store.Load(id) : null;
            var profile = load?.Profile ?? NewProfile(id);
            if (load != null && load.Profile == null)
            { MessageBox.Show("No se pudo leer el perfil:\n" + string.Join("\n", load.Issues.Select(x => x.Message)), "APRS Station"); return 1; }

            var inventory = WindowsAudio.Capture();   // enumeracion de solo lectura
            var audio = new AudioSetupModel(profile, inventory, store, new AsioChannelDetector());   // ASIO solo con «Detectar canales» confirmado
            Application.Run(new AudioSetupForm(audio, WindowsAudio.Capture, null, null));
            return 0;
        }
        catch (Exception e) { MessageBox.Show(e.Message, "APRS Station"); return 1; }
    }

    private static Profile NewProfile(string id)
    {
        var p = SampleProfiles.FictitiousRxOnly(); p.Id = id; p.Name = "Perfil ficticio nuevo"; return p;
    }
}
