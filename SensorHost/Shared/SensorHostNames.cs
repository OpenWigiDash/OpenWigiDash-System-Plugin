using System.Security.Principal;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// Os nomes do OpenWigiDash Sensor Host, num lugar só: o plugin e o helper compilam este arquivo, então os dois
/// lados sempre combinam. Não renomeie sem pensar em quem já instalou: a pasta e a tarefa ficam no PC.
/// </summary>
internal static class SensorHostNames
{
    /// <summary>Nome do produto, como aparece no Agendador de Tarefas e nas propriedades do exe.</summary>
    public const string Product = "OpenWigiDash Sensor Host";

    public const string ExeName = "OpenWigiDash.SensorHost.exe";

    /// <summary>Pasta própria do OpenWigiDash no Agendador de Tarefas.</summary>
    public const string TaskFolder = @"\OpenWigiDash";

    /// <summary>O processo que pode falar com o helper: o Manager, que carrega o plugin.</summary>
    public const string ManagerExeName = "OpenWigiDashManager.exe";

    /// <summary>Muda quando a conversa pelo pipe muda; versão diferente = "atualizar o sensor".</summary>
    /// <summary>3: uma tarefa e um helper (SYSTEM) para todas as contas do PC; as tarefas por usuário saem.</summary>
    /// <summary>4: o pedido <c>FPS &lt;pid&gt;</c>, o contador de quadros do jogo em primeiro plano.</summary>
    public const int ProtocolVersion = 4;

    /// <summary>
    /// <c>C:\Program Files\OpenWigiDash\SensorHost</c>, ao lado de Service, Manager e Widgets do instalador. Precisa
    /// ser uma pasta onde só administrador escreve: a tarefa roda este exe elevado, e um exe numa pasta do usuário
    /// viraria um jeito de qualquer programa ganhar admin sem UAC.
    /// </summary>
    public static string InstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenWigiDash", "SensorHost");

    public static string InstalledExe => Path.Combine(InstallDirectory, ExeName);

    /// <summary>
    /// Uma tarefa para o PC inteiro: quem instala (um admin, uma vez) deixa a temperatura pronta para todas as contas.
    /// </summary>
    public const string TaskName = "Sensor Host";

    /// <summary>Caminho completo: <c>\OpenWigiDash\Sensor Host</c>.</summary>
    public const string TaskPath = TaskFolder + @"\" + TaskName;

    /// <summary>As tarefas por usuário da versão 2 ("Sensor Host (victo)"), que a instalação apaga.</summary>
    public const string LegacyTaskPrefix = "Sensor Host (";

    /// <summary><c>\\.\pipe\OpenWigiDash.SensorHost</c>, no padrão do <c>OpenWigiDash.v1</c> do serviço.</summary>
    public const string PipeName = "OpenWigiDash.SensorHost";

    /// <summary>Argumento do <c>install</c> para não instalar o PawnIO: só o FPS foi pedido, e ele não precisa do driver.</summary>
    public const string NoDriverFlag = "--no-driver";

    /// <summary>Nome da conta sem o domínio ("victo"); o SID se o Windows não traduzir.</summary>
    internal static string AccountName(SecurityIdentifier user)
    {
        try
        {
            var account = user.Translate(typeof(NTAccount)).Value;
            var slash = account.LastIndexOf('\\');
            var name = slash >= 0 ? account[(slash + 1)..] : account;
            return string.IsNullOrWhiteSpace(name) ? user.Value : name;
        }
        catch (SystemException)
        {
            return user.Value;
        }
    }
}
