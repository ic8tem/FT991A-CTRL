using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

public class MenuTests
{
    [Fact]
    public void Tabella_completa_e_ordinata()
    {
        Assert.Equal(153, Ft991Menu.Items.Count);
        for (var i = 0; i < 153; i++) Assert.Equal(i + 1, Ft991Menu.Items[i].Number);
        Assert.All(Ft991Menu.Items, m => Assert.False(string.IsNullOrWhiteSpace(m.Name)));
        Assert.Null(Ft991Menu.Get(0));
        Assert.Null(Ft991Menu.Get(154));
        Assert.Equal("CAT RTS", Ft991Menu.Get(33)!.Name);
    }

    [Fact]
    public void Nessuna_voce_DT_GAIN_nella_tabella_del_manuale() =>
        Assert.DoesNotContain(Ft991Menu.Items, m => m.Name.Contains("DT GAIN", StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData(33, "EX0330;", "0", "DISABLE")]
    [InlineData(33, "EX0331;", "1", "ENABLE")]
    [InlineData(31, "EX0313;", "3", "38400 bps")]
    [InlineData(18, "EX0181;", "1", "MESSAGE")]
    [InlineData(1, "EX0010300;", "0300", "0300")]   // voce numerica: resta il valore grezzo
    public void RawValue_e_Decode(int n, string reply, string raw, string decoded)
    {
        var item = Ft991Menu.Get(n)!;
        Assert.Equal($"EX{n:D3};", item.ReadCommand);
        Assert.Equal(raw, item.RawValue(reply));
        Assert.Equal(decoded, item.Decode(raw));
    }

    [Theory]
    [InlineData(33, "EX031;")]   // risposta di un'altra voce
    [InlineData(33, "?;")]
    [InlineData(33, null)]
    [InlineData(33, "EX0331")]   // senza terminatore
    public void RawValue_rifiuta_risposte_estranee(int n, string? reply) => Assert.Null(Ft991Menu.Get(n)!.RawValue(reply));

    [Fact]
    public void Decode_valore_fuori_elenco_resta_grezzo() => Assert.Equal("7", Ft991Menu.Get(33)!.Decode("7"));

    [Fact]
    public async Task Lettura_completa_dal_simulatore_con_larghezze_del_manuale()
    {
        await using var h = new CatHarness();
        var values = await Ft991Menu.ReadAllAsync(h.Cat);
        Assert.Equal(153, values.Count);
        Assert.All(values, kv => Assert.NotNull(kv.Value));
        foreach (var item in Ft991Menu.Items.Where(m => m.Digits > 0))
            Assert.Equal(item.Digits, values[item.Number]!.Length);
        Assert.Equal("DISABLE", Ft991Menu.Get(33)!.Decode(values[33]));
        // Solo letture: il simulatore non ha ricevuto alcuna scrittura EX.
        Assert.All(h.Radio.Received.Where(c => c.StartsWith("EX")), c => Assert.Equal(6, c.Length));
    }

    [Fact]
    public void Simulatore_rifiuta_scrittura_di_RADIO_ID()
    {
        var radio = new FT991A.Sim.Ft991Simulator();
        Assert.Equal("?;", radio.Process("EX087D00001;"));
    }
}
