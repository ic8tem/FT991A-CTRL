using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

public class FilterWidthTests
{
    [Theory]   // manuale CAT 1711-D, tabella SH
    [InlineData('2', false, 15, 2500)]
    [InlineData('2', false, 17, 2700)]
    [InlineData('1', false, 0, 2400)]
    [InlineData('1', false, 21, 3200)]
    [InlineData('2', true, 0, 1500)]
    [InlineData('2', true, 5, 1100)]
    [InlineData('2', false, 5, 1100)]      // esiste solo nella colonna stretta
    [InlineData('3', false, 0, 2400)]
    [InlineData('7', true, 0, 500)]
    [InlineData('3', false, 16, 2400)]
    [InlineData('3', true, 1, 50)]
    [InlineData('C', false, 0, 500)]
    [InlineData('8', true, 0, 300)]
    [InlineData('C', false, 15, 2000)]
    [InlineData('C', false, 17, 3000)]
    [InlineData('C', false, 18, null)]
    [InlineData('5', false, 3, 9000)]
    [InlineData('4', true, null, 9000)]
    [InlineData('E', false, null, 16000)]
    [InlineData('2', false, null, null)]
    [InlineData(null, false, 10, null)]
    public void Larghezza_in_Hz(char? mode, bool narrow, int? index, int? hz) =>
        Assert.Equal(hz, Ft991.FilterWidthHz(mode, narrow, index));

    [Fact]
    public void Ogni_indice_della_barra_ha_un_valore()
    {
        foreach (var mode in "1236789C")
            for (var i = 0; i <= Ft991.MaxWidthIndex(mode); i++)
            {
                Assert.NotNull(Ft991.FilterWidthHz(mode, false, i));
                Assert.NotNull(Ft991.FilterWidthHz(mode, true, i));
            }
    }
}
