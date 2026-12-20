using System.Globalization;

namespace OpenWigiDash.SystemPlugin.Bluetooth;

/// <summary>Estado do rádio Bluetooth do PC.</summary>
public enum RadioState
{
    /// <summary>Sem adaptador Bluetooth (ou desativado no Gerenciador de Dispositivos).</summary>
    Unavailable,
    On,
    Off,
}

/// <summary>Um aparelho Bluetooth clássico pareado com o PC.</summary>
/// <param name="Address">Endereço (MAC) em 48 bits.</param>
/// <param name="ClassOfDevice">Classe do aparelho (fone, celular, teclado...), para o ícone automático.</param>
/// <param name="IsAudio">Fone, headset ou caixa com driver de áudio: conecta e desconecta como nas Configurações.</param>
public sealed record BluetoothDevice(ulong Address, string Name, uint ClassOfDevice, bool Connected, bool IsAudio)
{
    public string AddressText => FormatAddress(Address);

    /// <summary>"E4:92:82:48:61:DF".</summary>
    public static string FormatAddress(ulong address) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => ((address >> (8 * (5 - i))) & 0xFF).ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>Aceita "E4:92:82:48:61:DF", "E4-92-..." ou "E492824861DF".</summary>
    public static bool TryParseAddress(string? text, out ulong address)
    {
        address = 0;
        var hex = (text ?? "").Replace(":", "").Replace("-", "").Trim();
        return hex.Length == 12 && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    /// <summary>Ícone automático (chave da <see cref="Icons.IconLibrary"/>) pela classe do aparelho.</summary>
    public static string GuessGlyph(uint classOfDevice, string? name)
    {
        var major = (classOfDevice >> 8) & 0x1F;
        var minor = (classOfDevice >> 2) & 0x3F;
        switch (major)
        {
            case 1:
                return "laptop";
            case 2:
                return "phone";
            case 4:
                // Áudio/vídeo: 1 = headset, 6 = fone de ouvido, 5 = alto-falante, 4 = microfone.
                return minor switch { 1 => "headset", 4 => "microphone", 5 => "speaker", 6 => "headphones", _ => GuessByName(name) ?? "headphones" };
            case 5:
                // Periférico: bits 7..6 = teclado/mouse; bits 5..2 = tipo (1 joystick, 2 gamepad).
                if ((minor & 0xF) is 1 or 2)
                    return "game";
                return ((classOfDevice >> 6) & 3) switch { 1 => "keyboard", 2 => "mouse", 3 => "keyboard", _ => "bluetooth" };
            case 6:
                return "printer";
        }
        return GuessByName(name) ?? "bluetooth";
    }

    private static string? GuessByName(string? name)
    {
        var lower = (name ?? "").ToLowerInvariant();
        if (lower.Contains("buds") || lower.Contains("airpods") || lower.Contains("fone") || lower.Contains("headphone"))
            return "headphones";
        if (lower.Contains("headset"))
            return "headset";
        if (lower.Contains("controller") || lower.Contains("controle") || lower.Contains("gamepad"))
            return "game";
        if (lower.Contains("speaker") || lower.Contains("caixa") || lower.Contains("jbl"))
            return "speaker";
        return null;
    }
}
