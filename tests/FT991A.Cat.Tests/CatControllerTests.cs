using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

/// <summary>Motore CAT contro il FT-991A simulato: funzionamento normale e guasti tipici del collegamento.</summary>
public class CatControllerTests
{
    [Fact]
    public async Task Query_FA_restituisce_la_frequenza_della_radio()
    {
        await using var h = new CatHarness();
        h.Radio.FreqA = 7_074_000;

        var reply = await h.Cat.QueryAsync("FA;");

        Assert.Equal("FA007074000;", reply);
        Assert.Equal(7_074_000, Ft991.ParseLong(reply, "FA"));
    }

    [Fact]
    public async Task Comando_normalizzato_maiuscolo_e_con_punto_e_virgola()
    {
        await using var h = new CatHarness();

        var reply = await h.Cat.QueryAsync(" md0 ");

        Assert.Equal("MD02;", reply);
        Assert.Equal("MD0;", h.Radio.Received[^1]);
    }

    [Fact]
    public async Task Set_non_attende_risposta_e_modifica_la_radio()
    {
        await using var h = new CatHarness();

        await h.Cat.SetAsync(Ft991.SetFrequency('A', 21_074_000));
        var reply = await h.Cat.QueryAsync("FA;");

        Assert.Equal(21_074_000, h.Radio.FreqA);
        Assert.Equal("FA021074000;", reply);
        Assert.Empty(h.Errors);
    }

    [Fact]
    public async Task Risposta_a_pezzi_di_un_byte_viene_ricomposta()
    {
        await using var h = new CatHarness(p => { p.Faults.ChunkSize = 1; p.Faults.ChunkGap = TimeSpan.FromMilliseconds(1); });

        var reply = await h.Cat.QueryAsync("FA;", TimeSpan.FromSeconds(1));

        Assert.Equal("FA014074000;", reply);
    }

    [Fact]
    public async Task Frame_non_richiesto_prima_della_risposta_viene_scartato()
    {
        await using var h = new CatHarness();
        h.Faults.UnsolicitedBeforeNextReply.Enqueue("MD03;");   // es. Auto-Information
        h.Faults.UnsolicitedBeforeNextReply.Enqueue("FB003573000;");

        var reply = await h.Cat.QueryAsync("FA;");

        Assert.Equal("FA014074000;", reply);
        Assert.True(h.LogContains("MD03;  (inatteso per FA;, scartato)"));
    }

    [Fact]
    public async Task Risposta_tardiva_non_finisce_al_comando_successivo()
    {
        await using var h = new CatHarness();
        h.Faults.ExtraDelayByPrefix["FA"] = TimeSpan.FromMilliseconds(1000);  // FA arriva ben dopo il timeout (250 ms)
        h.Faults.ExtraDelayByPrefix["MD"] = TimeSpan.FromMilliseconds(1500);  // MD0 arriva dopo il FA tardivo (margini ampi: test in parallelo)

        await Assert.ThrowsAsync<TimeoutException>(() => h.Cat.QueryAsync("FA;"));
        var md = await h.Cat.QueryAsync("MD0;", TimeSpan.FromSeconds(4));

        Assert.Equal("MD02;", md);
        Assert.True(h.LogContains("FA014074000;  (inatteso per MD0;, scartato)"));
    }

    [Fact]
    public async Task Risposta_tardiva_arrivata_tra_due_comandi_viene_scartata_prima_del_nuovo_invio()
    {
        await using var h = new CatHarness();
        h.Faults.ExtraDelayByPrefix["FA"] = TimeSpan.FromMilliseconds(800);   // arriva ben dopo il timeout (250 ms)

        await Assert.ThrowsAsync<TimeoutException>(() => h.Cat.QueryAsync("FA;"));
        await Task.Delay(900);   // il FA tardivo (≈800 ms) è ora nel buffer
        h.Faults.ExtraDelayByPrefix.Clear();
        var md = await h.Cat.QueryAsync("MD0;", TimeSpan.FromSeconds(2));

        Assert.Equal("MD02;", md);
        Assert.True(h.LogContains("FA014074000;  (non richiesto, scartato)"));
    }

    [Fact]
    public async Task Punto_interrogativo_diventa_CatException_e_la_coda_prosegue()
    {
        await using var h = new CatHarness();

        var ex = await Assert.ThrowsAsync<CatException>(() => h.Cat.QueryAsync("ZZ;"));
        Assert.Contains("ZZ;", ex.Message);

        Assert.Equal("FA014074000;", await h.Cat.QueryAsync("FA;"));
    }

    [Fact]
    public async Task Errore_su_un_comando_di_impostazione_viene_registrato_al_comando_successivo()
    {
        await using var h = new CatHarness();

        await h.Cat.SetAsync("FA999999999;");   // frequenza fuori gamma → la radio risponde ?;
        await Task.Delay(50);
        var reply = await h.Cat.QueryAsync("FA;");

        Assert.Equal("FA014074000;", reply);
        Assert.True(h.LogContains("comando precedente rifiutato"));
    }

    [Fact]
    public async Task Radio_muta_produce_timeout_e_resta_connessa()
    {
        await using var h = new CatHarness(p => p.Faults.Mute = true);

        await Assert.ThrowsAsync<TimeoutException>(() => h.Cat.QueryAsync("FA;"));

        Assert.True(h.Cat.IsConnected);
        Assert.True(h.LogContains("Timeout: nessuna risposta a FA;"));
        h.Faults.Mute = false;
        Assert.Equal("FA014074000;", await h.Cat.QueryAsync("FA;"));
    }

    [Fact]
    public async Task Byte_non_validi_vengono_segnalati_e_il_frame_resta_integro()
    {
        await using var h = new CatHarness();
        h.Faults.GarbageBeforeNextReply.Enqueue(new byte[] { 0xFF, 0x00, 0x80, 0xFE });

        var reply = await h.Cat.QueryAsync("FA;");

        Assert.Equal("FA014074000;", reply);
        Assert.True(h.LogContains("byte non validi"));
    }

    [Fact]
    public async Task Scrittura_bloccata_da_handshake_indica_il_menu_033()
    {
        await using var h = new CatHarness(p => p.Faults.WriteBlocked = true);

        var ex = await Assert.ThrowsAsync<CatException>(() => h.Cat.QueryAsync("FA;"));

        Assert.Contains("033", ex.Message);
        Assert.True(h.Cat.IsConnected);
        h.Faults.WriteBlocked = false;
        Assert.Equal("FA014074000;", await h.Cat.QueryAsync("FA;"));
    }

    [Fact]
    public async Task Richieste_concorrenti_ricevono_ognuna_la_propria_risposta()
    {
        await using var h = new CatHarness(p => p.Faults.ChunkSize = 3);
        h.Radio.FreqB = 3_573_000;

        var tasks = Enumerable.Range(0, 60).Select(i => (i % 3) switch
        {
            0 => h.Cat.QueryAsync("FA;", TimeSpan.FromSeconds(2)),
            1 => h.Cat.QueryAsync("FB;", TimeSpan.FromSeconds(2)),
            _ => h.Cat.QueryAsync("MD0;", TimeSpan.FromSeconds(2)),
        }).ToArray();
        var replies = await Task.WhenAll(tasks);

        for (var i = 0; i < replies.Length; i++)
        {
            var expected = (i % 3) switch { 0 => "FA014074000;", 1 => "FB003573000;", _ => "MD02;" };
            Assert.Equal(expected, replies[i]);
        }
    }

    [Fact]
    public async Task Test_1000_letture_FA_senza_timeout()
    {
        await using var h = new CatHarness(p => p.Faults.ResponseDelay = TimeSpan.Zero);

        var ok = 0;
        for (var i = 0; i < 1000; i++)
            if (await h.Cat.QueryAsync("FA;") == "FA014074000;") ok++;

        Assert.Equal(1000, ok);
        Assert.Empty(h.Errors);
    }

    [Fact]
    public async Task Risposte_perse_producono_solo_timeout_mai_dati_sbagliati()
    {
        await using var h = new CatHarness(p => p.Faults.DropProbability = 0.2);
        h.Cat.DefaultTimeout = TimeSpan.FromMilliseconds(120);

        int ok = 0, timeouts = 0;
        for (var i = 0; i < 60; i++)
        {
            var cmd = i % 2 == 0 ? "FA;" : "MD0;";
            try
            {
                var reply = await h.Cat.QueryAsync(cmd);
                Assert.Equal(cmd == "FA;" ? "FA014074000;" : "MD02;", reply);
                ok++;
            }
            catch (TimeoutException) { timeouts++; }
        }

        Assert.True(timeouts > 0, "con il 20% di perdite qualche timeout è atteso");
        Assert.True(ok > timeouts);
    }

    [Fact]
    public async Task Disconnessione_completa_le_richieste_in_coda_senza_bloccarsi()
    {
        var h = new CatHarness(p => p.Faults.Mute = true);
        var pending = Enumerable.Range(0, 5).Select(_ => h.Cat.QueryAsync("FA;", TimeSpan.FromSeconds(10))).ToArray();

        var disconnect = h.Cat.DisconnectAsync();
        var finished = await Task.WhenAny(disconnect, Task.Delay(3000));

        Assert.Same(disconnect, finished);
        foreach (var p in pending)
            await Assert.ThrowsAsync<CatException>(() => p);
        Assert.False(h.Cat.IsConnected);
        Assert.Equal(new[] { true, false }, h.ConnectionEvents.ToArray());
        Assert.Throws<InvalidOperationException>(() => { _ = h.Cat.QueryAsync("FA;"); });
    }

    [Fact]
    public async Task Cavo_scollegato_porta_a_disconnessione_pulita()
    {
        await using var h = new CatHarness();
        Assert.Equal("FA014074000;", await h.Cat.QueryAsync("FA;"));

        h.Faults.Unplugged = true;
        await Wait.Until(() => !h.Cat.IsConnected);

        Assert.Contains(false, h.ConnectionEvents);
        Assert.True(h.LogContains("Lettura seriale interrotta"));
    }

    [Fact]
    public async Task Riconnessione_dopo_disconnessione()
    {
        var cat = new CatController { PostWriteDelayMs = 0 };
        cat.Connect(new FT991A.Sim.SimulatedTransport());
        Assert.Equal("FA014074000;", await cat.QueryAsync("FA;"));
        await cat.DisconnectAsync();

        cat.Connect(new FT991A.Sim.SimulatedTransport());
        Assert.Equal("FA014074000;", await cat.QueryAsync("FA;"));
        await cat.DisposeAsync();
    }

    [Fact]
    public async Task Seconda_connessione_senza_chiudere_la_prima_viene_rifiutata()
    {
        await using var h = new CatHarness();
        Assert.Throws<InvalidOperationException>(() => h.Cat.Connect(new FT991A.Sim.SimulatedTransport()));
        Assert.Equal("FA014074000;", await h.Cat.QueryAsync("FA;"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("F")]
    [InlineData("FA;FB;")]
    [InlineData("FAè;")]
    public async Task Comandi_non_validi_vengono_rifiutati_prima_dell_invio(string command)
    {
        await using var h = new CatHarness();
        Assert.Throws<ArgumentException>(() => { _ = h.Cat.QueryAsync(command); });
        Assert.Empty(h.Radio.Received);
    }

    [Fact]
    public async Task Richiesta_annullata_non_blocca_la_coda()
    {
        await using var h = new CatHarness();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Cat.QueryAsync("FA;", null, cts.Token));
        Assert.Equal("MD02;", await h.Cat.QueryAsync("MD0;"));
    }
}
