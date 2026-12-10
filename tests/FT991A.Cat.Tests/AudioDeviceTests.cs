// Test della scelta della scheda audio: nome con il numero cambiato, abbinamento alla porta CAT, livello.
using FT991A.Ctrl.Cw;

namespace FT991A.Cat.Tests;

public class AudioDeviceTests
{
    private static AudioDevice Dev(int i, string name, AudioApi api = AudioApi.Wasapi) => new(i, api, name, 1, 48000, 0.01);

    [Theory]
    [InlineData("Microfono (5- USB Audio CODEC)", "Microfono (USB Audio CODEC)")]
    [InlineData("5- USB Audio CODEC", "USB Audio CODEC")]
    [InlineData("Microfono (Realtek(R) Audio)", "Microfono (Realtek(R) Audio)")]
    [InlineData("Linea (12- USB Audio CODEC )", "Linea (USB Audio CODEC )")]
    public void BaseName_toglie_il_numero_di_Windows(string name, string expected) =>
        Assert.Equal(expected, AudioDevices.BaseName(name));

    [Fact]
    public void Find_ritrova_la_scheda_quando_cambia_il_numero()
    {
        var list = new[] { Dev(0, "Microfono (Realtek(R) Audio)"), Dev(1, "Microfono (6- USB Audio CODEC)") };
        Assert.Equal(1, AudioDevices.Find(list, "Microfono (5- USB Audio CODEC)")!.Index);
    }

    [Fact]
    public void Find_preferisce_il_nome_identico_e_accetta_il_taglio_di_MME()
    {
        var list = new[] { Dev(0, "Microfono (5- USB Audio CODEC)", AudioApi.Mme), Dev(1, "Microfono (6- USB Audio CODEC)", AudioApi.Mme) };
        Assert.Equal(1, AudioDevices.Find(list, "Microfono (6- USB Audio CODEC)")!.Index);
        var cut = new[] { Dev(3, "Microphone (5- USB Audio CODEC", AudioApi.Mme) };
        Assert.Equal(3, AudioDevices.Find(cut, "Microphone (5- USB Audio CODEC)")!.Index);
        Assert.Null(AudioDevices.Find(list, "Altoparlanti (Realtek)"));
    }

    [Fact]
    public void Find_con_due_schede_uguali_sceglie_quella_della_radio()
    {
        // numeri scambiati dopo un riavvio: il nome salvato ora indica l'altra radio
        var list = new[] { Dev(0, "Microfono (5- USB Audio CODEC)"), Dev(1, "Microfono (6- USB Audio CODEC)") };
        Assert.Equal(0, AudioDevices.Find(list, "Microfono (5- USB Audio CODEC)")!.Index);
        Assert.Equal(1, AudioDevices.Find(list, "Microfono (5- USB Audio CODEC)", d => d.Index == 1)!.Index);
        // se il filtro non decide (nessuna o entrambe), vale il nome
        Assert.Equal(0, AudioDevices.Find(list, "Microfono (5- USB Audio CODEC)", _ => true)!.Index);
    }

    [Fact]
    public void SuggestRadio_usa_l_abbinamento_tra_piu_CODEC()
    {
        var list = new[] { Dev(0, "Microfono (Realtek(R) Audio)"), Dev(1, "Microfono (5- USB Audio CODEC)"), Dev(2, "Microfono (6- USB Audio CODEC)") };
        Assert.Equal(1, AudioDevices.SuggestRadio(list)!.Index);
        Assert.Equal(2, AudioDevices.SuggestRadio(list, d => d.Index == 2)!.Index);
    }

    // Due FT-991A collegati: ognuno ha un hub interno con CP2105 e USB Audio CODEC.
    private static readonly Guid RadioA = Guid.NewGuid(), RadioB = Guid.NewGuid();
    private static readonly Guid Pc = new("00000000-0000-0000-ffff-ffffffffffff");

    private static List<PnpNode> TwoRadios(bool sameContainer) => new()
    {
        // radio A dietro l'hub HUB_A
        new(@"USB\VID_0424&PID_2512\HUB_A", "Hub USB generico", RadioA, @"USB\ROOT_HUB30\1"),
        new(@"USB\VID_10C4&PID_EA70\A1", "Silicon Labs Dual CP2105 USB to UART Bridge", RadioA, @"USB\VID_0424&PID_2512\HUB_A"),
        new(@"USB\VID_10C4&PID_EA70&MI_00\A1_00", "Silicon Labs Dual CP2105 USB to UART Bridge: Enhanced COM Port (COM5)", RadioA, @"USB\VID_10C4&PID_EA70\A1"),
        new(@"USB\VID_08BB&PID_2900\A2", "USB Audio CODEC", sameContainer ? RadioA : RadioB, @"USB\VID_0424&PID_2512\HUB_A"),
        new(@"SWD\MMDEVAPI\{0.0.1.00000000}.{aaaa}", "Microfono (6- USB Audio CODEC)", sameContainer ? RadioA : RadioB, null),
        // radio B dietro l'hub HUB_B
        new(@"USB\VID_0424&PID_2512\HUB_B", "Hub USB generico", Guid.NewGuid(), @"USB\ROOT_HUB30\2"),
        new(@"USB\VID_10C4&PID_EA70&MI_00\B1_00", "Silicon Labs Dual CP2105 USB to UART Bridge: Enhanced COM Port (COM9)", Guid.NewGuid(), @"USB\VID_10C4&PID_EA70\B1"),
        new(@"SWD\MMDEVAPI\{0.0.1.00000000}.{bbbb}", "Microfono (5- USB Audio CODEC)", Guid.NewGuid(), null),
        // scheda del PC e uscita audio della radio A (non di registrazione)
        new(@"SWD\MMDEVAPI\{0.0.1.00000000}.{cccc}", "Microfono (Realtek(R) Audio)", Pc, null),
        new(@"SWD\MMDEVAPI\{0.0.0.00000000}.{dddd}", "Altoparlanti (6- USB Audio CODEC)", RadioA, null),
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // contenitori diversi: decide l'hub comune
    public void L_abbinamento_riconosce_la_scheda_della_radio(bool sameContainer)
    {
        var nodes = TwoRadios(sameContainer);
        Assert.True(RadioAudio.IsRadioAudio(nodes, "COM5", "Microfono (6- USB Audio CODEC)"));
        Assert.False(RadioAudio.IsRadioAudio(nodes, "COM5", "Microfono (5- USB Audio CODEC)"));
        Assert.False(RadioAudio.IsRadioAudio(nodes, "COM5", "Microfono (Realtek(R) Audio)"));
        Assert.False(RadioAudio.IsRadioAudio(nodes, "COM7", "Microfono (6- USB Audio CODEC)"));
        // MME taglia il nome a 31 caratteri
        Assert.True(RadioAudio.IsRadioAudio(nodes, "COM5", "Microfono (6- USB Audio CODEC"));
    }

    [Fact]
    public void ReadPresent_non_si_rompe()
    {
        var nodes = RadioAudio.ReadPresent();
        Assert.NotNull(nodes);
        if (OperatingSystem.IsWindows()) Assert.NotEmpty(nodes);
    }

    [Fact]
    public void Livello_basso_muto_e_saturo()
    {
        var m = new LevelMonitor();
        double t = 0;
        void Feed(double db, double seconds) { for (double end = t + seconds; t < end; t += 0.02) m.Update(db, t); }

        Feed(-30, 6);
        Assert.Equal(AudioLevelState.Ok, m.State);
        Feed(-60, 4);
        Assert.Equal(AudioLevelState.Ok, m.State);      // non ancora 5 s
        Feed(-60, 1.5);
        Assert.Equal(AudioLevelState.Low, m.State);
        Feed(-140, 3.5);
        Assert.Equal(AudioLevelState.Silent, m.State);
        Feed(-0.2, 0.1);
        Assert.Equal(AudioLevelState.Clipping, m.State);
        Feed(-25, 1);
        Assert.Equal(AudioLevelState.Clipping, m.State); // resta segnalato 2 s
        Feed(-25, 1.5);
        Assert.Equal(AudioLevelState.Ok, m.State);
        Assert.NotEmpty(LevelMonitor.Describe(AudioLevelState.Low));
        Assert.Empty(LevelMonitor.Describe(AudioLevelState.Ok));
    }
}
