using MarcenariaAssistente.Application;
using Xunit;

namespace MarcenariaAssistente.Tests.Application;

public class NormalizadorTests
{
    [Theory]
    [InlineData("MDF Branco TX 15mm", "mdf branco tx 15mm")]
    [InlineData("Dobradiça 35mm com Amortecedor", "dobradica 35mm com amortecedor")]
    [InlineData("  Corrediça   Telescópica  45cm ", "corredica telescopica 45cm")]
    [InlineData("Puxador Alumínio NÃO AÇO", "puxador aluminio nao aco")]
    public void Normalizar_DeveRemoverAcentosEEspacosExtras(string entrada, string esperado)
    {
        var resultado = Normalizador.Normalizar(entrada);
        Assert.Equal(esperado, resultado);
    }
}
