using MarcenariaAssistente.Domain.Precificacao;
using Xunit;

namespace MarcenariaAssistente.Tests.Domain;

public class MotorOrcamentoTests
{
    private readonly ParametrosPrecificacao _parametrosPadrao = new()
    {
        ValorDiariaOficina = 400m,
        MargemLucroPercentual = 30m,
        TaxasPercentual = 5m,
        AproveitamentoChapaPercentual = 82m,
        PerdaFitaPercentual = 10m,
        InsumosDiversosPercentual = 5m,
        PermitirMeiaChapa = false
    };

    private readonly InsumoPreco _chapaPadrao = new("1", "MDF Branco TX 15mm", "chapa", 280.00m);
    private readonly InsumoPreco _fundoPadrao = new("2", "MDF Branco 6mm", "chapa", 130.00m);
    private readonly InsumoPreco _fitaPadrao = new("3", "Fita de borda branca", "metro", 1.20m);
    private readonly InsumoPreco _dobradicaPadrao = new("4", "Dobradiça 35mm amortecedor", "un", 9.50m);
    private readonly InsumoPreco _corredicaPadrao = new("5", "Corrediça telescópica 45cm", "par", 28.00m);
    private readonly InsumoPreco _puxadorPadrao = new("6", "Puxador perfil", "un", 15.00m);

    [Fact]
    public void Calcular_BalcaoCozinhaSimples_DeveGerarCustosEPrecoFinalValidos()
    {
        // Balcão de 2m x 0.85m x 0.55m, 2 portas e 3 gavetas, 2 dias de diária
        var modulo = new Modulo
        {
            Descricao = "Balcão inferior de cozinha",
            LarguraM = 2.0m,
            AlturaM = 0.85m,
            ProfundidadeM = 0.55m,
            Quantidade = 1,
            Portas = 2,
            Gavetas = 3,
            Prateleiras = 1,
            TemFundo = true,
            Chapa = _chapaPadrao,
            ChapaFundo = _fundoPadrao
        };

        var projeto = new Projeto
        {
            Cliente = "Sr. Carlos",
            Ambiente = "Cozinha",
            Modulos = [modulo],
            DiasTrabalho = 2,
            FitaBorda = _fitaPadrao,
            Dobradica = _dobradicaPadrao,
            Corredica = _corredicaPadrao,
            Puxador = _puxadorPadrao
        };

        var resultado = MotorOrcamento.Calcular(projeto, _parametrosPadrao);

        // Verificações
        Assert.NotNull(resultado);
        Assert.True(resultado.CustoMateriais > 0, "Custo de materiais deve ser maior que zero");
        Assert.Equal(800m, resultado.CustoMaoDeObra); // 2 dias * R$ 400
        Assert.True(resultado.CustoTotal > resultado.CustoMaoDeObra);
        Assert.True(resultado.PrecoFinal > resultado.CustoTotal);
        Assert.Empty(resultado.Avisos);

        // Mínimo de chapas: deve cobrar pelo menos 1 chapa inteira principal e 1 de fundo
        var linhaChapa = resultado.Materiais.FirstOrDefault(m => m.Item == _chapaPadrao.Nome);
        Assert.NotNull(linhaChapa);
        Assert.True(linhaChapa.Quantidade >= 1m);
    }

    [Theory]
    [InlineData(0.80, 2)]
    [InlineData(1.50, 3)]
    [InlineData(2.10, 4)]
    public void DobradicasPorPorta_DeveSeguirFaixasDeAltura(decimal altura, int esperado)
    {
        var qtd = MotorOrcamento.DobradicasPorPorta(altura);
        Assert.Equal(esperado, qtd);
    }

    [Fact]
    public void ChapasNecessarias_ComMeiaChapa_DeveArredondarParaMeio()
    {
        var parametros = _parametrosPadrao with { PermitirMeiaChapa = true, AproveitamentoChapaPercentual = 82m };
        // Área chapa = ~5.0875 * 0.82 = ~4.17m² úteis
        // Se usar 5m², precisa de 1.19 chapas -> arredonda para 1.5 chapas
        var chapas = MotorOrcamento.ChapasNecessarias(5.0m, parametros);
        Assert.Equal(1.5m, chapas);
    }
}
