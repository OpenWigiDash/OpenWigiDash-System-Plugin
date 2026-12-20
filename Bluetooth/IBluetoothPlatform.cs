namespace OpenWigiDash.SystemPlugin.Bluetooth;

/// <summary>O que os widgets de Bluetooth usam do Windows (trocado por um falso nos testes).</summary>
public interface IBluetoothPlatform
{
    RadioState RadioState { get; }

    /// <summary>Liga ou desliga o rádio, como a chave da Central de Ações. Devolve <c>false</c> se o Windows recusou.</summary>
    Task<bool> SetRadioAsync(bool on, CancellationToken cancellationToken = default);

    /// <summary>Aparelhos clássicos pareados, com o estado de conexão de agora.</summary>
    IReadOnlyList<BluetoothDevice> GetPairedDevices();

    /// <summary>O aparelho como o Windows mostra agora, ou <c>null</c> se não está mais pareado.</summary>
    BluetoothDevice? GetDevice(ulong address);

    /// <summary>
    /// Conecta e espera conectar, com novas tentativas (o fone às vezes ignora o primeiro pedido).
    /// <paramref name="services"/>: serviços que um <see cref="DisconnectAsync"/> anterior desligou (aparelhos que não
    /// são de áudio). <c>false</c> = não conectou a tempo.
    /// </summary>
    Task<bool> ConnectAsync(ulong address, IReadOnlyList<Guid>? services, CancellationToken cancellationToken = default);

    /// <summary>
    /// Desconecta e espera cair. Fone e caixa: como o "Desconectar" das Configurações. Os outros: desliga os serviços
    /// do aparelho, que ficam na <see cref="DisconnectResult.Services"/> para o <see cref="ConnectAsync"/> religar.
    /// </summary>
    Task<DisconnectResult> DisconnectAsync(ulong address, CancellationToken cancellationToken = default);

    /// <summary>O rádio ligou/desligou ou algum aparelho conectou/desconectou.</summary>
    event Action? Changed;
}

/// <param name="Disconnected">O aparelho caiu.</param>
/// <param name="Services">Serviços desligados para derrubar a conexão (vazio para fones e caixas).</param>
public sealed record DisconnectResult(bool Disconnected, IReadOnlyList<Guid> Services);
