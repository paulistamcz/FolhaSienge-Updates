using System.Data.Odbc;
using System.Globalization;
using System.IO;

namespace FolhaSienge;

public class DbService
{
    public const string Usuario = "EXTERNO";
    public const string Senha = "123654";

    /// <summary>Empresa (codi_emp) selecionada no app. Usada em todas as consultas.</summary>
    public static int Empresa = 1;

    private static string? _pastaDados;

    /// <summary>
    /// Pasta central de dados (D:\SiengeApp, compartilhada entre usuários),
    /// com retorno à pasta do executável se inacessível.
    /// </summary>
    public static string PastaDados
    {
        get
        {
            if (_pastaDados != null) return _pastaDados;
            try
            {
                const string central = @"D:\SiengeApp";
                if (!Directory.Exists(central)) Directory.CreateDirectory(central);
                File.WriteAllText(Path.Combine(central, "_ok.tmp"), "ok");
                File.Delete(Path.Combine(central, "_ok.tmp"));
                _pastaDados = central;
            }
            catch { _pastaDados = AppContext.BaseDirectory; }
            return _pastaDados;
        }
    }

    /// <summary>
    /// Caminho de um arquivo de dados, migrando o que existir ao lado do
    /// executável para a pasta central no primeiro uso.
    /// </summary>
    public static string ArquivoDados(string nome)
    {
        string dest = Path.Combine(PastaDados, nome);
        try
        {
            if (!File.Exists(dest))
            {
                string origem = Path.Combine(AppContext.BaseDirectory, nome);
                if (File.Exists(origem)) File.Copy(origem, dest);
            }
        }
        catch { }
        return dest;
    }

    /// <summary>Mapeamento da coluna B (centro Domínio -&gt; obra Sienge), informado a cada geração.</summary>
    public static Dictionary<int, int> MapaCentrosSienge { get; set; } = new();

    /// <summary>Centro a gravar na coluna B: o mapeado, ou o original se não houver mapa.</summary>
    public static int CentroCsv(int centro) =>
        MapaCentrosSienge.TryGetValue(centro, out var s) && s > 0 ? s : centro;

    /// <summary>Arquivo do mapeamento DE-PARA (EMPRESA;DOMINIO;SIENGE).</summary>
    public static string ArquivoMapaCentros => ArquivoDados("mapeamento_centros.csv");

    /// <summary>Lê o mapeamento DE-PARA do disco para a empresa (vazio = identidade).</summary>
    public static Dictionary<int, int> CarregarMapaCentros(int empresa)
    {
        var baseOf = new Dictionary<int, int>();
        foreach (var kv in BaseCombinada())
            if (kv.Key.Emp == empresa) baseOf[kv.Key.Centro] = kv.Value.B;
        var arquivo = new Dictionary<int, int>();
        try
        {
            var arq = ArquivoMapaCentros;
            if (File.Exists(arq))
            {
                foreach (var lin in File.ReadAllLines(arq))
                {
                    var p = lin.Split(';');
                    if (p.Length < 3) continue;
                    if (int.TryParse(p[0].Trim(), out var emp) && emp == empresa &&
                        int.TryParse(p[1].Trim(), out var de) && int.TryParse(p[2].Trim(), out var para) && para > 0)
                        arquivo[de] = para;
                }
            }
        }
        catch { }
        // A planilha (base combinada) é a fonte do B: vence o arquivo salvo.
        return MesclarMapa(arquivo, baseOf);
    }

    /// <summary>Arquivo da personalização por linha da grade (EMPRESA;CENTRO;G;H;I;J).</summary>
    public static string ArquivoApropriacaoLinhas => ArquivoDados("apropriacao_linhas.csv");

    /// <summary>
    /// Calcula o que persistir da grade: para cada centro, o valor final quando
    /// difere do BASELINE (pré-preenchido sem a camada salva) ou null quando
    /// voltou ao baseline (limpa o salvo). Última linha do centro vence.
    /// IMPORTANTE: comparar contra o baseline, nunca contra o exibido (que já
    /// inclui o salvo) — senão reabrir sem mexer apagaria a personalização.
    /// </summary>
    public static Dictionary<int, (string G, string H, string I, string J)?> NovasApropriacoesSalvas(
        Dictionary<int, (string G, string H, string I, string J)> pre,
        IEnumerable<(int Centro, string G, string H, string I, string J)> finais)
    {
        var r = new Dictionary<int, (string G, string H, string I, string J)?>();
        foreach (var f in finais)
        {
            var atual = ((f.G ?? "").Trim(), (f.H ?? "").Trim(), (f.I ?? "").Trim(), (f.J ?? "").Trim());
            if (pre.TryGetValue(f.Centro, out var p) && p == atual) r[f.Centro] = null;
            else r[f.Centro] = atual;
        }
        return r;
    }

    /// <summary>Lê a personalização salva da grade para a empresa (centro Domínio → G/H/I/J).
    /// Cada linha guarda o baseline da planilha no momento do save (BG/BH/BI);
    /// se a planilha/mapa mudou desde então, o salvo está obsoleto e é ignorado.
    /// Linhas no formato antigo (sem baseline) são descartadas.</summary>
    public static Dictionary<int, (string G, string H, string I, string J)> CarregarApropriacaoLinhas(int empresa)
    {
        var r = new Dictionary<int, (string G, string H, string I, string J)>();
        var mapa = CarregarMapaCentros(empresa);
        foreach (var kv in CarregarTodasApropriacoesLinhas())
        {
            if (kv.Key.Emp != empresa) continue;
            var v = kv.Value;
            int b = mapa.TryGetValue(kv.Key.Centro, out var bb) ? bb : kv.Key.Centro;
            var pad = PadraoApropriacao(empresa, kv.Key.Centro);
            if (v.BG != b.ToString() || v.BH != (pad?.H ?? "") || v.BI != (pad?.I ?? ""))
                continue; // planilha alterada depois do save → deixa a planilha valer
            r[kv.Key.Centro] = (v.G, v.H, v.I, v.J);
        }
        return r;
    }

    private static Dictionary<(int Emp, int Centro), (string G, string H, string I, string J, string BG, string BH, string BI)> CarregarTodasApropriacoesLinhas()
    {
        var r = new Dictionary<(int Emp, int Centro), (string G, string H, string I, string J, string BG, string BH, string BI)>();
        try
        {
            var arq = ArquivoApropriacaoLinhas;
            if (!File.Exists(arq)) return r;
            foreach (var lin in File.ReadAllLines(arq))
            {
                var p = lin.Split(';');
                if (p.Length < 9) continue; // formato antigo (sem baseline) ou inválido
                if (int.TryParse(p[0].Trim(), out var emp) && int.TryParse(p[1].Trim(), out var de))
                {
                    string v(int i) => p[i].Trim();
                    r[(emp, de)] = (v(2), v(3), v(4), v(5), v(6), v(7), v(8));
                }
            }
        }
        catch { }
        return r;
    }

    /// <summary>
    /// Persiste a edição da grade (diff pré-preenchido × final): grava o que mudou
    /// com o baseline atual da planilha (BG/BH/BI), remove o que voltou ao
    /// sugerido; mantém as demais empresas/centros e descarta o formato antigo.
    /// </summary>
    public static void SalvarEdicaoApropriacao(int empresa,
        Dictionary<int, (string G, string H, string I, string J)> pre,
        IEnumerable<(int Centro, string G, string H, string I, string J)> finais)
    {
        try
        {
            var mapa = CarregarMapaCentros(empresa);
            var todas = CarregarTodasApropriacoesLinhas();
            foreach (var kv in NovasApropriacoesSalvas(pre, finais))
            {
                if (kv.Value == null) { todas.Remove((empresa, kv.Key)); continue; }
                int b = mapa.TryGetValue(kv.Key, out var bb) ? bb : kv.Key;
                var pad = PadraoApropriacao(empresa, kv.Key);
                todas[(empresa, kv.Key)] = (kv.Value.Value.G, kv.Value.Value.H, kv.Value.Value.I, kv.Value.Value.J,
                    b.ToString(), pad?.H ?? "", pad?.I ?? "");
            }
            var linhas = new List<string> { "EMPRESA;CENTRO;G;H;I;J;BG;BH;BI" };
            linhas.AddRange(todas.OrderBy(k => k.Key.Emp).ThenBy(k => k.Key.Centro)
                .Select(k => $"{k.Key.Emp};{k.Key.Centro};{k.Value.G};{k.Value.H};{k.Value.I};{k.Value.J};{k.Value.BG};{k.Value.BH};{k.Value.BI}"));
            File.WriteAllLines(ArquivoApropriacaoLinhas, linhas);
        }
        catch { }
    }

    /// <summary>
    /// Mescla pura: cópia do primeiro mapa, sobrescrita pelo segundo
    /// (o segundo tem prioridade quando a chave existe nos dois).
    /// </summary>
    public static Dictionary<int, int> MesclarMapa(Dictionary<int, int> baseOf, Dictionary<int, int> arquivo)
    {
        var r = new Dictionary<int, int>(baseOf);
        foreach (var kv in arquivo) r[kv.Key] = kv.Value;
        return r;
    }

    /// <summary>Linha de mapeamento lida da planilha (valores ainda crus).</summary>
    public record LinhaBaseXlsx(int EmpDom, int CentroDom, string EmpS, string CentroS, string Uc, string Item);

    /// <summary>
    /// Procura a planilha-base no central (Resumo*.xlsx, a mais recente). Null se ausente.
    /// </summary>
    public static string? ArquivoBasePlanilha()
    {
        try
        {
            var dir = PastaDados;
            if (!Directory.Exists(dir)) return null;
            return Directory.GetFiles(dir, "Resumo*.xlsx")
                .OrderByDescending(f => File.GetLastWriteTime(f))
                .FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>
    /// Lê os mapeamentos da planilha (todas as abas). Linha de dados = colunas
    /// A, B, D e E numéricas (centro/empresa Domínio, empresa/centro Sienge);
    /// UC e item "NAO POSSUI..." viram vazio. Ignora cabeçalhos e blocos vazios.
    /// </summary>
    public static List<LinhaBaseXlsx> LerBasePlanilha(string caminho)
    {
        var r = new List<LinhaBaseXlsx>();
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(caminho);
            var compartilhados = new List<string>();
            var ss = zip.GetEntry("xl/sharedStrings.xml");
            if (ss != null)
            {
                using var s = ss.Open();
                var doc = new System.Xml.XmlDocument();
                doc.Load(s);
                foreach (System.Xml.XmlNode si in doc.GetElementsByTagName("si"))
                    compartilhados.Add(si.InnerText);
            }
            string Cel(System.Xml.XmlNode c)
            {
                string t = "", v = "", inner = "";
                foreach (System.Xml.XmlAttribute at in c.Attributes!)
                    {
                        if (at.LocalName == "t") t = at.Value;
                    }
                foreach (System.Xml.XmlNode ch in c.ChildNodes)
                {
                    if (ch.LocalName == "v") v = ch.InnerText;
                    else if (ch.LocalName == "is") inner = ch.InnerText;
                }
                if (t == "s" && int.TryParse(v, out var idx) && idx >= 0 && idx < compartilhados.Count)
                    return compartilhados[idx];
                if (t == "inlineStr")
                    return inner != "" ? inner : v;
                return v;
            }
            foreach (var entry in zip.Entries
                         .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) &&
                                     e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(e => e.FullName))
            {
                using var s = entry.Open();
                var doc = new System.Xml.XmlDocument();
                doc.Load(s);
                foreach (System.Xml.XmlNode row in doc.GetElementsByTagName("row"))
                {
                    var cel = new Dictionary<int, string>();
                    foreach (System.Xml.XmlNode c in row.ChildNodes)
                    {
                        if (c.LocalName != "c") continue;
                        string refer = "";
                    foreach (System.Xml.XmlAttribute at in c.Attributes!)
                        if (at.LocalName == "r") refer = at.Value;
                        int letras = 0;
                        while (letras < refer.Length && char.IsLetter(refer[letras])) letras++;
                        int col = 0;
                        for (int k = 0; k < letras; k++)
                            col = col * 26 + (char.ToUpperInvariant(refer[k]) - 'A' + 1);
                        if (col >= 1) cel[col] = Cel(c);
                    }
                    if (!cel.TryGetValue(1, out var a) || !cel.TryGetValue(2, out var b) ||
                        !cel.TryGetValue(4, out var d) || !cel.TryGetValue(5, out var e5))
                        continue;
                    if (!int.TryParse(a.Trim(), out var centroDom) ||
                        !int.TryParse(b.Trim(), out var empDom) ||
                        !int.TryParse(d.Trim(), out _) ||
                        !int.TryParse(e5.Trim(), out _))
                        continue;
                    cel.TryGetValue(6, out var uc);
                    cel.TryGetValue(7, out var item);
                    r.Add(new LinhaBaseXlsx(empDom, centroDom, d.Trim(), e5.Trim(),
                        LimparNaoPossui(uc), LimparNaoPossui(item)));
                }
            }
        }
        catch { }
        return r;
    }

    private static string SemAcento(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in (s ?? "").Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) !=
                System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        return sb.ToString();
    }

    private static string LimparNaoPossui(string? v)
    {
        var t = (v ?? "").Trim();
        // A planilha usa "NÃO POSSUI" com til (e variações); compara sem acento.
        return SemAcento(t).StartsWith("NAO POSSUI", StringComparison.OrdinalIgnoreCase) ? "" : t;
    }

    /// <summary>
    /// Valida uma linha da planilha contra o espelho (puro, testável): o centro
    /// precisa existir e pertencer à empresa indicada; a empresa precisa existir.
    /// Retorna (ok, motivo quando rejeitada).
    /// </summary>
    public static (bool Ok, string Motivo) ValidarLinhaBase(LinhaBaseXlsx lin,
        Dictionary<string, string> centroEmpresa, HashSet<string> empresas)
    {
        if (!empresas.Contains(lin.EmpS))
            return (false, $"empresa Sienge {lin.EmpS} inexistente no espelho");
        if (!centroEmpresa.TryGetValue(lin.CentroS, out var empDono))
            return (false, $"centro Sienge {lin.CentroS} inexistente no espelho (atualize)");
        if (!empDono.Trim().Equals(lin.EmpS.Trim(), StringComparison.OrdinalIgnoreCase))
            return (false, $"centro {lin.CentroS} é da empresa {empDono}, planilha diz {lin.EmpS}");
        return (true, "");
    }

    private static DateTime _baseXlsxQuando = DateTime.MinValue;
    private static string? _baseXlsxArquivo;
    private static Dictionary<(int Emp, int Centro), (int B, string G, string H, string I)>? _baseCombinada;
    /// <summary>Motivos das linhas da planilha ignoradas na última carga (para log).</summary>
    public static List<string> AvisosBasePlanilha { get; } = new();

    /// <summary>
    /// Base combinada: oficial embutida + planilha (validada) por cima.
    /// Recarrega quando a planilha ou o espelho mudam. Linha rejeitada é
    /// ignorada (vale a embutida) e o motivo vai para AvisosBasePlanilha + log.
    /// </summary>
    public static Dictionary<(int Emp, int Centro), (int B, string G, string H, string I)> BaseCombinada()
    {
        try
        {
            var arq = ArquivoBasePlanilha();
            var espObras = SiengeApi.CarregarEspelhoObras();
            var espEmps = SiengeApi.CarregarEspelhoEmpresas();
            if (_baseCombinada != null && string.Equals(_baseXlsxArquivo, arq, StringComparison.OrdinalIgnoreCase) &&
                (arq == null || File.GetLastWriteTime(arq) <= _baseXlsxQuando) &&
                espObras.Data <= _baseXlsxQuando && espEmps.Data <= _baseXlsxQuando)
                return _baseCombinada;
            var comb = new Dictionary<(int Emp, int Centro), (int B, string G, string H, string I)>(BaseOficialCentros);
            AvisosBasePlanilha.Clear();
            if (arq != null)
            {
                var centroEmpresa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in espObras.Obras) centroEmpresa[o.Codigo.Trim()] = o.Empresa.Trim();
                var empresas = new HashSet<string>(espEmps.Empresas.Select(e => e.Id.Trim()), StringComparer.OrdinalIgnoreCase);
                int ok = 0, fora = 0;
                foreach (var lin in LerBasePlanilha(arq))
                {
                    var (valida, motivo) = ValidarLinhaBase(lin, centroEmpresa, empresas);
                    if (!valida)
                    {
                        fora++;
                        AvisosBasePlanilha.Add($"Dom {lin.EmpDom}/{lin.CentroDom} -> Sienge {lin.EmpS}/{lin.CentroS}: {motivo}");
                        continue;
                    }
                    if (int.TryParse(lin.CentroS, out var b))
                    {
                        comb[(lin.EmpDom, lin.CentroDom)] = (b, lin.EmpS, lin.Uc, NormalizarItem(lin.Item));
                        ok++;
                    }
                    else
                    {
                        fora++;
                        AvisosBasePlanilha.Add($"Dom {lin.EmpDom}/{lin.CentroDom}: centro '{lin.CentroS}' inválido");
                    }
                }
                _baseXlsxQuando = DateTime.Now;
                _baseXlsxArquivo = arq;
                Logger.LogUso("BASE_XLSX",
                    $"{Path.GetFileName(arq)}: {ok} linha(s), {fora} ignorada(s)" +
                    (fora > 0 ? " [" + string.Join(" | ", AvisosBasePlanilha) + "]" : ""));
            }
            _baseCombinada = comb;
            return comb;
        }
        catch
        {
            return new Dictionary<(int Emp, int Centro), (int B, string G, string H, string I)>(BaseOficialCentros);
        }
    }

    /// <summary>
    /// Base oficial Domínio→Sienge (planilha "Resumo de obras e apropriações - Sienge X Dominio", 22/09/2026,
    /// validada contra a API: 55/56; COMODORO usa o centro 549, pois o 391 da planilha é da empresa 61).
    /// Chave (empresa Domínio, centro Domínio); valor (B = centro Sienge, G = empresa Sienge,
    /// H = unidade construtiva, I = item do orçamento). H/I vazios = "NAO POSSUI" (só empresa+centro).
    /// </summary>
    public static readonly Dictionary<(int Emp, int Centro), (int B, string G, string H, string I)> BaseOficialCentros = new()
    {
        [(1, 129)] = (228, "55", "", ""),
        [(1, 131)] = (302, "55", "", ""),
        [(1, 130)] = (303, "55", "", ""),
        [(1, 180)] = (502, "98", "", ""),
        [(1, 171)] = (494, "98", "5", "00.000.001.001"),
        [(1, 1)] = (1, "1", "26", "ITEM 01.010"),
        [(1, 165)] = (430, "1", "1", "ITEM 01.001"),
        [(1, 154)] = (331, "73", "", ""),
        [(1, 174)] = (357, "1", "1", "ITEM 01.002"),
        [(1, 531)] = (531, "112", "1", "00.000.024.001"),
        [(1, 181)] = (549, "1", "", ""),
        [(1, 544)] = (544, "1", "1", "00.000.004.015"),
        [(1, 233)] = (233, "1", "1", "ITEM 01.002"),
        [(1, 556)] = (556, "1", "", ""),
        // RESID. VERDES CAMPOS - MT: empresa 115, centro 550, item 00.000.003.005
        // (não está na planilha; entra pela base oficial).
        [(1, 550)] = (550, "115", "", "00.000.003.005"),
        [(1, 176)] = (462, "1", "1", "ITEM 01.001"),
        [(1, 140)] = (1, "1", "2", "ITEM 01.001"),
        [(1, 124)] = (246, "1", "", ""),
        [(1, 149)] = (347, "1", "", ""),
        [(1, 150)] = (348, "1", "", ""),
        [(1, 148)] = (343, "1", "", ""),
        [(1, 69)] = (110, "1", "", ""),
        [(1, 144)] = (329, "1", "", ""),
        [(1, 177)] = (523, "1", "", ""),
        [(1, 161)] = (414, "1", "1", "ITEM 00.000.000.002"),
        [(1, 170)] = (191, "53", "", ""),
        [(1, 178)] = (505, "53", "", ""),
        [(1, 179)] = (513, "104", "1", "ITEM 00.001.004.007"),
        [(1, 167)] = (431, "1", "1", "ITEM 00.000.001.010"),
        [(1, 172)] = (463, "1", "1", "ITEM 00.000.001.010"),
        [(1, 162)] = (413, "84", "1", "ITEM 02.004"),
        [(1, 134)] = (281, "1", "", ""),
        [(1, 141)] = (307, "1", "", ""),
        [(1, 151)] = (11, "1", "1", "ITEM 00.000.005.001"),
        [(1, 160)] = (412, "1", "1", "ITEM 00.000.001.010"),
        [(4, 1)] = (39, "2", "26", "item 01.009"),
        [(4, 42)] = (455, "2", "", ""),
        [(4, 45)] = (530, "111", "", ""),
        [(4, 552)] = (552, "2", "", ""),
        [(4, 40)] = (309, "2", "", ""),
        [(55, 2)] = (507, "105", "1", "item 00.000.024.004"),
        [(53, 2)] = (521, "97", "1", "item 00.000.001.005"),
        [(59, 2)] = (525, "108", "1", "item 00.000.004.003"),
        [(15, 2)] = (192, "50", "", ""),
        [(44, 2)] = (274, "62", "", ""),
        [(51, 2)] = (442, "88", "", ""),
        [(43, 2)] = (232, "61", "1", "item 00.004.000.001"),
        [(47, 2)] = (355, "75", "1", "item 01.001.004"),
        [(46, 2)] = (323, "72", "", ""),
        [(45, 2)] = (310, "68", "", ""),
        [(48, 5)] = (381, "81", "1", "item 00.000.022.001"),
        [(48, 7)] = (384, "81", "1", "item 00.000.022.001"),
        [(57, 2)] = (516, "86", "1", "ITEM 02"),
        [(57, 3)] = (515, "86", "1", "ITEM 02"),
        [(57, 5)] = (518, "86", "1", "ITEM 02"),
        [(57, 7)] = (522, "86", "1", "ITEM 02"),
        [(57, 6)] = (519, "86", "1", "ITEM 02"),
    };

    /// <summary>Padrão G/H/I da base combinada (oficial + planilha) para (empresa, centro); null se fora da base.
    /// O item (I) sai só com números (remove prefixo "ITEM " da planilha).</summary>
    public static (string G, string H, string I)? PadraoApropriacao(int empresa, int centro) =>
        BaseCombinada().TryGetValue((empresa, centro), out var v) ? (v.G, v.H, NormalizarItem(v.I)) : null;

    /// <summary>
    /// Pré-preenchimento de uma linha da grade (puro, testável).
    /// O salvo (que já passou pelo gate da planilha em CarregarApropriacaoLinhas)
    /// vence o oficial; planilha vale quando não há salvo; lembrado só com tudo vazio.
    /// Precedência: informado &gt; salvo &gt; planilha (base) &gt; lembrado.
    /// </summary>
    public static (string G, string H, string I, string J) PrefillLinha(
        int empresa, int centro, int b,
        string gInf, string hInf, string iInf, string jInf,
        string g0, string h0, string i0, string j0, bool tudoVazio,
        Dictionary<int, (string G, string H, string I, string J)>? salvos)
    {
        string? gs = null, hs = null, is2 = null, js = null;
        bool temSalvo = false;
        if (salvos != null && salvos.TryGetValue(centro, out var sv))
        {
            temSalvo = true;
            gs = sv.G; hs = sv.H; is2 = sv.I; js = sv.J;
        }
        var pad = PadraoApropriacao(empresa, centro);
        string G = gInf != "" ? gInf : (gs ?? b.ToString());
        string H = hInf != "" ? hInf : (temSalvo ? hs! : (pad != null ? pad.Value.H : (tudoVazio ? h0 : "")));
        string I = iInf != "" ? iInf : (temSalvo ? is2! : (pad != null ? pad.Value.I : (tudoVazio ? i0 : "")));
        string J = jInf != "" ? jInf : (temSalvo ? js! : (tudoVazio ? j0 : ""));
        return (G, H, I, J);
    }

    /// <summary>Item do orçamento só com números: remove prefixo "ITEM " (qualquer caixa) e aparas.</summary>
    public static string NormalizarItem(string item)
    {
        var t = (item ?? "").Trim();
        if (t.StartsWith("ITEM ", StringComparison.OrdinalIgnoreCase)) t = t.Substring(5).Trim();
        return t;
    }

    /// <summary>Grava o mapeamento DE-PARA da empresa no disco (mescla com o existente; mantém as demais).</summary>
    public static void SalvarMapaCentros(int empresa, Dictionary<int, int> mapa)
    {
        try
        {
            var todos = new Dictionary<(int Emp, int De), int>();
            var arq = ArquivoMapaCentros;
            if (File.Exists(arq))
            {
                foreach (var lin in File.ReadAllLines(arq))
                {
                    var p = lin.Split(';');
                    if (p.Length < 3) continue;
                    if (int.TryParse(p[0].Trim(), out var emp) &&
                        int.TryParse(p[1].Trim(), out var de) && int.TryParse(p[2].Trim(), out var para) && para > 0)
                        todos[(emp, de)] = para;
                }
            }
            foreach (var kv in mapa)
                if (kv.Value > 0) todos[(empresa, kv.Key)] = kv.Value;
            var linhas = new List<string> { "EMPRESA;DOMINIO;SIENGE" };
            linhas.AddRange(todos.OrderBy(k => k.Key.Emp).ThenBy(k => k.Key.De)
                .Select(k => $"{k.Key.Emp};{k.Key.De};{k.Value}"));
            File.WriteAllLines(arq, linhas);
        }
        catch { }
    }

    public static readonly string[] EnginesCandidatos =
    {
        "srvcontabil",
        "Servidor_Dominio17",
        "SQLANYs_Servidor_Dominio17",
        "servidor_dominio",
        "Dominio",
    };

    public static readonly string[] BancosCandidatos =
    {
        "Contabil",
        "contabil",
        "DOMINIO",
        "dominio",
    };

    public static readonly string[] HostsCandidatos =
    {
        "contabil",
        "srvcontabil",
        "Servidor_Dominio17",
        "servidor_dominio",
    };

    /// <summary>
    /// Detecta os servidores SQL Anywhere que estão respondendo na máquina (via ODBC).
    /// Retorna descrições tipo "srvcontabil / Contabil" ou "contabil / srvcontabil / Contabil".
    /// </summary>
    public static List<string> DetectarServidores()
    {
        var achados = new List<string>();
        foreach (var eng in EnginesCandidatos)
        {
            foreach (var db in BancosCandidatos)
            {
                var cs = $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};ENG={eng};DBN={db}";
                try
                {
                    using var conn = new OdbcConnection(cs);
                    conn.Open();
                    conn.Close();
                    achados.Add($"{eng} / {db}");
                }
                catch
                {
                    // tenta o próximo
                }
            }
        }

        // tenta pela rede (TCP/IP) em cada host candidato, quando o broadcast não funciona
        foreach (var host in HostsCandidatos)
        {
            if (!PortaAberta(host, 2638, 1500)) continue;
            foreach (var eng in EnginesCandidatos)
            {
                foreach (var db in BancosCandidatos)
                {
                    var cs = MontarConnectionStringRede(host, eng, db);
                    try
                    {
                        using var conn = new OdbcConnection(cs);
                        conn.Open();
                        conn.Close();
                        achados.Add($"{host} / {eng} / {db}");
                    }
                    catch
                    {
                        // tenta o próximo
                    }
                }
            }
        }
        return achados.Distinct().ToList();
    }

    /// <summary>
    /// Tenta conectar em um host específico (nome ou IP) pela rede (TCP/IP, porta 2638).
    /// Retorna a descrição do banco no formato "host / engine / db", ou null se falhar.
    /// </summary>
    public static string? DetectarHost(string host)
    {
        // pré-checa a porta 2638 (timeout curto) para não travar em host inalcançável
        if (!PortaAberta(host, 2638, 2000)) return null;

        foreach (var eng in EnginesCandidatos)
        {
            foreach (var db in BancosCandidatos)
            {
                var cs = MontarConnectionStringRede(host, eng, db);
                try
                {
                    using var conn = new OdbcConnection(cs);
                    conn.Open();
                    conn.Close();
                    return $"{host} / {eng} / {db}";
                }
                catch
                {
                    // tenta o próximo
                }
            }
        }
        return null;
    }

    private static bool PortaAberta(string host, int porta, int timeoutMs)
    {
        try
        {
            using var cliente = new System.Net.Sockets.TcpClient();
            var t = cliente.ConnectAsync(host, porta);
            return t.Wait(timeoutMs) && cliente.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Busca arquivos contabil.db apenas em caminhos já conhecidos (rápido).
    /// </summary>
    public static List<string> BuscarBancos(string caminho = "")
    {
        var nomes = new[] { "contabil.db", "contabil.db1", "domínio.db", "dominio.db" };
        var conhecidos = new[]
        {
            @"C:\Users\Eduardo\Desktop\api engemat\banco\contabil.db",
            @"C:\Users\Eduardo\Desktop\api engemat\contabil.db",
            @"C:\Users\Eduardo\Downloads\contabil.db",
            @"C:\Contabil\contabil.db",
        };
        var encontrados = new List<string>();

        if (!string.IsNullOrWhiteSpace(caminho) && Directory.Exists(caminho))
        {
            try
            {
                encontrados.AddRange(new DirectoryInfo(caminho)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => nomes.Contains(f.Name.ToLowerInvariant()))
                    .Select(f => f.FullName));
            }
            catch { }
        }

        foreach (var c in conhecidos)
        {
            if (File.Exists(c))
                encontrados.Add(c);
        }

        return encontrados.Distinct().ToList();
    }

    public string MontarConnectionString(string banco, string engine)
    {
        // banco pode ser um arquivo (.db) ou uma descrição "engine / db" ou "host / engine / db"
        if (banco.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(banco))
            return $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};DBF={banco}";

        var partes = banco.Split('/');
        if (partes.Length >= 3)
            return $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};ENG={partes[1].Trim()};DBN={partes[2].Trim()};LINKS=tcpip(host={partes[0].Trim()};port=2638);ConnectionTimeout=3";
        if (partes.Length == 2)
            return $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};ENG={partes[0].Trim()};DBN={partes[1].Trim()}";

        return $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};ENG={engine};DBN={banco}";
    }

    public static string MontarConnectionStringRede(string host, string engine, string db)
    {
        return $"DRIVER={{SQL Anywhere 17}};UID={Usuario};PWD={Senha};ENG={engine.Trim()};DBN={db.Trim()};LINKS=tcpip(host={host.Trim()};port=2638);ConnectionTimeout=3";
    }

    public OdbcConnection TestarConexao(string connectionString)
    {
        var conn = new OdbcConnection(connectionString);
        conn.Open();
        return conn;
    }

    public static string FormatarCompetencia(object? valor)
    {
        if (valor == null || valor == DBNull.Value)
            return "";
        if (valor is DateTime dt)
            return dt.ToString("MM/yyyy");
        string s = valor.ToString() ?? "";
        if (DateTime.TryParse(s, out var dt2))
            return dt2.ToString("MM/yyyy");
        return s.Length >= 7 ? s.Substring(3, 2) + "/" + s.Substring(0, 4) : s;
    }

    public static string CompetenciaParaSql(string comp)
    {
        // "12/2025" -> "2025-12-01"
        if (DateTime.TryParseExact(comp, "MM/yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM-dd");
        return comp;
    }

    public List<string> ListarCompetencias(OdbcConnection conn)
    {
        var lista = new List<string>();
        using var cmd = new OdbcCommand(
            "SELECT DISTINCT l.competencia FROM bethadba.foliquidosfil l " +
            "WHERE l.codi_emp = " + DbService.Empresa + " ORDER BY l.competencia DESC", conn);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var f = FormatarCompetencia(rd[0]);
            if (!string.IsNullOrEmpty(f))
                lista.Add(f);
        }
        return lista;
    }

    /// <summary>
    /// Lista as empresas (codi_emp) que possuem folha registrada (foliquidosfil),
    /// com o nome fantasia/razão vindo de geempre quando existir.
    /// </summary>
    public List<(int Codigo, string Nome, string Razao)> ListarEmpresas(OdbcConnection conn)
    {
        var lista = new List<(int, string, string)>();
        using var cmd = new OdbcCommand(
            "SELECT DISTINCT l.codi_emp, g.razao_emp, g.fantasia_emp " +
            "FROM bethadba.foliquidosfil l " +
            "LEFT JOIN bethadba.geempre g ON l.codi_emp = g.codi_emp " +
            "ORDER BY l.codi_emp", conn);
        using var rd = cmd.ExecuteReader();
        var usados = new HashSet<int>();
        while (rd.Read())
        {
            int cod = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            if (!usados.Add(cod)) continue;
            string razao = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            string fantasia = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!;
            string nome = string.IsNullOrWhiteSpace(fantasia) ? razao : fantasia;
            lista.Add((cod, nome, razao));
        }
        return lista;
    }

    public List<(int Codigo, string Nome)> ListarCentrosCusto(OdbcConnection conn, string comp, int tipoProcess = 11)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string)>();
        using var cmd = new OdbcCommand(
            "SELECT DISTINCT e.i_ccustos, c.nome " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = ? " +
            "ORDER BY e.i_ccustos", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        cmd.Parameters.AddWithValue("tipo", tipoProcess);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cod = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            lista.Add((cod, nome));
        }
        return lista;
    }

    /// <summary>Todos os centros de custo da empresa (foccustos), mesmo sem lançamento no mês.</summary>
    public List<(int Codigo, string Nome)> ListarTodosCentrosCusto(OdbcConnection conn)
    {
        var lista = new List<(int, string)>();
        using var cmd = new OdbcCommand(
            "SELECT i_ccustos, MIN(nome) FROM bethadba.foccustos " +
            "WHERE codi_emp = " + DbService.Empresa + " GROUP BY i_ccustos ORDER BY i_ccustos", conn);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cod = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            lista.Add((cod, nome));
        }
        return lista;
    }

    public (int Empregados, decimal Total) TotalPorCentro(OdbcConnection conn, string comp, int centro, int tipoProcess = 11)
    {
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT COUNT(*), SUM(f.liquido) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = ? " +
            "AND e.i_ccustos = ?", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        cmd.Parameters.AddWithValue("tipo", tipoProcess);
        cmd.Parameters.AddWithValue("centro", centro);
        using var rd = cmd.ExecuteReader();
        if (rd.Read())
        {
            int n = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            decimal tot = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
            return (n, tot);
        }
        return (0, 0m);
    }

    public List<(int Codigo, string Nome, int Empregados, decimal Total)> ResumoCentrosCusto(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(*), SUM(f.liquido) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 " +
            "GROUP BY e.i_ccustos, c.nome ORDER BY e.i_ccustos", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cod = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal tot = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            lista.Add((cod, nome, emp, tot));
        }
        return lista;
    }

    /// <summary>Monta uma linha do CSV Sienge (12 colunas separadas por ';').</summary>
    public static string LinhaCsv(string verba, string cc, string credorCodigo, string credorNome,
        string valor, string vencimento, string obra, string unidade, string itemOrcamento,
        string departamento, string doc, string obs) =>
        $"{verba};{cc};{credorCodigo};{credorNome};{valor};{vencimento};{obra};{unidade};{itemOrcamento};{departamento};{doc};{obs}";

    /// <summary>Documento da linha: a base, ou base + sequencial quando numerado.</summary>
    public static string DocLinha(string competenciaDoc, bool numerarDoc, int i) =>
        numerarDoc ? $"{competenciaDoc} {i}" : competenciaDoc;

    /// <summary>
    /// Monta a base do documento (coluna K): RRRRVVVCCCDDMMAA = 4 aleatórios +
    /// verba (D3) + credor numérico (D3) + data (ddMMyy). Ex.: 3249001001200926.
    /// O aleatório é único por arquivo; a sequência por linha garante a unicidade.
    /// </summary>
    public static string GerarDocBase(int verba, string credorCodigo, DateTime data, int aleatorio)
    {
        int credor = int.TryParse((credorCodigo ?? "").Trim(), out var c) && c >= 0 ? c : 0;
        return $"{aleatorio:0000}{verba:D3}{credor:D3}{data:ddMMyy}";
    }

    /// <summary>
    /// Observação compacta da coluna L: "REF. A {desc} {MM/AAAA} - {nome}"
    /// com complemento (ex.: período das férias) e texto digitado (L) no fim.
    /// </summary>
    public static string ObsRef(string descRef, string compRef, string nome, string complemento = "", string extra = "")
    {
        var cab = "REF. A " + (descRef ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(compRef)) cab += " " + compRef.Trim();
        var obs = $"{cab} - {(nome ?? "").Trim()}";
        if (!string.IsNullOrWhiteSpace(complemento)) obs += " - " + complemento.Trim();
        if (!string.IsNullOrWhiteSpace(extra)) obs += " - " + extra.Trim();
        return obs;
    }

    public static string GerarCsv(
        List<(int Centro, string Nome, int Empregados, decimal Total, string CredorCodigo, string CredorNome)> linhas,
        string vencimento, string verba, string competenciaDoc, string observacao = "",
        string obra = "", string unidade = "", string itemOrcamento = "", string departamento = "", string sufixoObs = "",
        bool numerarDoc = false,
        IReadOnlyList<(string G, string H, string I, string J)>? apropriacoes = null,
        string descRef = "", string compRef = "", string extra = "")
    {
        var sb = new System.Text.StringBuilder();
        int i = 1, idx = 0;
        foreach (var l in linhas)
        {
            var ap = (apropriacoes != null && idx < apropriacoes.Count)
                ? apropriacoes[idx]
                : (G: obra, H: unidade, I: itemOrcamento, J: departamento);
            idx++;
            var cc = CentroCsv(l.Centro).ToString("D4");
            var credorCodigo = string.IsNullOrWhiteSpace(l.CredorCodigo) ? $"CRED{i:D2}" : l.CredorCodigo;
            var credorNome = string.IsNullOrWhiteSpace(l.CredorNome) ? l.Nome : l.CredorNome;
            var valor = l.Total.ToString("0.00", CultureInfo.InvariantCulture);
            // Modelo novo: "REF. A ... - CENTRO DE CUSTO: nome"; legado quando sem descRef.
            var obs = descRef.Trim() != ""
                ? ObsRef(descRef, compRef, "CENTRO DE CUSTO: " + l.Nome, "", extra)
                : LegadoObs(observacao, l.Nome, sufixoObs);
            var docLinha = DocLinha(competenciaDoc, numerarDoc, i);
            sb.AppendLine(LinhaCsv(verba, cc, credorCodigo, credorNome, valor, vencimento, ap.G, ap.H, ap.I, ap.J, docLinha, obs));
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Observação legada: prefixo (ex.: credor) + nome + sufixo função.</summary>
    private static string LegadoObs(string observacao, string nome, string sufixoObs)
    {
        // Observação: se informada (ex.: nome do credor), acrescenta o nome do centro por linha.
        var obs = string.IsNullOrWhiteSpace(observacao) ? nome : $"{observacao} - {nome}";
        // Sufixo final do campo L (ex.: "ADIANTAMENTO 09/26").
        if (!string.IsNullOrWhiteSpace(sufixoObs)) obs += " " + sufixoObs.Trim();
        return obs;
    }

    /// <summary>
    /// Folha líquida por empregado (analítico) da competência, tipo_process 11.
    /// Retorna (Centro, NomeEmpregado, Empregado, Liquido) por pessoa.
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Liquido)>
        ListarFolhaAnalitica(OdbcConnection conn, string comp, int tipoProcess = 11)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), f.i_empregados, ROUND(f.liquido, 2) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = ? " +
            "AND ROUND(f.liquido, 2) > 0 " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        cmd.Parameters.AddWithValue("tipo", tipoProcess);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal liq = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            lista.Add((cc, nome, emp, liq));
        }
        return lista;
    }

    /// <summary>
    /// Gera CSV analítico (1 linha por empregado) no layout Sienge.
    /// Layout: verba;centro;credorCodigo;credorNome;valor;vencimento;obra;unidade;item;depto;doc;obs
    /// credorCodigo/credorNome da verba são aplicados a todas as linhas (o credor
    /// do pagamento é a empresa/verba; o nome do empregado vai na observação L).
    /// </summary>
    public static string GerarCsvAnalitico(
        List<(int Centro, string NomeEmpregado, int Empregado, decimal Liquido)> linhas,
        string vencimento, string verba, string credorCodigo, string credorNome,
        string competenciaDoc, string observacao = "",
        string obra = "", string unidade = "", string itemOrcamento = "", string departamento = "", string sufixoObs = "",
        bool numerarDoc = false,
        IReadOnlyList<(string G, string H, string I, string J)>? apropriacoes = null,
        string descRef = "", string compRef = "", string extra = "")
    {
        var sb = new System.Text.StringBuilder();
        int i = 1, idx = 0;
        foreach (var l in linhas)
        {
            var ap = (apropriacoes != null && idx < apropriacoes.Count)
                ? apropriacoes[idx]
                : (G: obra, H: unidade, I: itemOrcamento, J: departamento);
            idx++;
            var cc = CentroCsv(l.Centro).ToString("D4");
            var valor = l.Liquido.ToString("0.00", CultureInfo.InvariantCulture);
            var obs = descRef.Trim() != ""
                ? ObsRef(descRef, compRef, l.NomeEmpregado, "", extra)
                : LegadoObs(observacao, l.NomeEmpregado, sufixoObs);
            var docLinha = DocLinha(competenciaDoc, numerarDoc, i);
            sb.AppendLine(LinhaCsv(verba, cc, credorCodigo, credorNome, valor, vencimento, ap.G, ap.H, ap.I, ap.J, docLinha, obs));
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Férias por empregado num período (analítico) - período = INÍCIO DO GOZO
    /// (f.INICIO_GOZO); sem data de gozo, cai para a data de pagamento.
    /// Retorna (Centro, NomeEmpregado, Empregado, Valor, IniGozo, FimGozo, Dias)
    /// por concessão, usando o líquido (PROVENTOS − DESCONTOS), igual ao recibo.
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor, DateTime IniGozo, DateTime FimGozo, int Dias)>
        ListarFeriasAnalitica(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        var lista = new List<(int, string, int, decimal, DateTime, DateTime, int)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), f.I_EMPREGADOS, ROUND((f.PROVENTOS - f.DESCONTOS), 2), " +
            "f.INICIO_GOZO, f.FIM_GOZO, f.DIAS_FERIAS " +
            "FROM bethadba.FOFERIAS f " +
            "LEFT JOIN bethadba.foempregados e ON f.CODI_EMP = e.codi_emp AND f.I_EMPREGADOS = e.i_empregados " +
            "WHERE f.CODI_EMP = " + DbService.Empresa + " AND ISNULL(f.INICIO_GOZO, f.DATA_PAGTO) >= ? AND ISNULL(f.INICIO_GOZO, f.DATA_PAGTO) <= ? " +
            "AND ROUND((f.PROVENTOS - f.DESCONTOS), 2) > 0 " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            DateTime gozoIni = rd.IsDBNull(4) ? DateTime.MinValue : Convert.ToDateTime(rd[4]);
            DateTime gozoFim = rd.IsDBNull(5) ? DateTime.MinValue : Convert.ToDateTime(rd[5]);
            int dias = rd.IsDBNull(6) ? 0 : Convert.ToInt32(rd[6]);
            lista.Add((cc, nome, emp, val, gozoIni, gozoFim, dias));
        }
        return lista;
    }

    /// <summary>
    /// Férias por centro (completo) num período (início do gozo; sem data de gozo,
    /// cai para a data de pagamento). Líquido = PROVENTOS − DESCONTOS.
    /// Retorna (Centro, Nome, Empregados, Total, IniGozoMin, FimGozoMax, DiasTotal).
    /// </summary>
    public List<(int Centro, string Nome, int Empregados, decimal Total, DateTime IniGozo, DateTime FimGozo, int Dias)>
        ResumoFeriasCentros(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        var lista = new List<(int, string, int, decimal, DateTime, DateTime, int)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(*), ROUND(SUM(f.PROVENTOS - f.DESCONTOS), 2), " +
            "MIN(f.INICIO_GOZO), MAX(f.FIM_GOZO), SUM(f.DIAS_FERIAS) " +
            "FROM bethadba.FOFERIAS f " +
            "LEFT JOIN bethadba.foempregados e ON f.CODI_EMP = e.codi_emp AND f.I_EMPREGADOS = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE f.CODI_EMP = " + DbService.Empresa + " AND ISNULL(f.INICIO_GOZO, f.DATA_PAGTO) >= ? AND ISNULL(f.INICIO_GOZO, f.DATA_PAGTO) <= ? " +
            "AND ROUND((f.PROVENTOS - f.DESCONTOS), 2) > 0 " +
            "GROUP BY e.i_ccustos, c.nome ORDER BY e.i_ccustos", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal tot = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            DateTime gozoIni = rd.IsDBNull(4) ? DateTime.MinValue : Convert.ToDateTime(rd[4]);
            DateTime gozoFim = rd.IsDBNull(5) ? DateTime.MinValue : Convert.ToDateTime(rd[5]);
            int dias = rd.IsDBNull(6) ? 0 : Convert.ToInt32(rd[6]);
            lista.Add((cc, nome, emp, tot, gozoIni, gozoFim, dias));
        }
        return lista;
    }

    /// <summary>Monta o trecho de período das férias (ex.: "PERIODO 01/09/2026 A 30/09/2026 30 DIAS").</summary>
    public static string PeriodoFerias(DateTime ini, DateTime fim, int dias)
    {
        if (ini == DateTime.MinValue || fim == DateTime.MinValue)
            return "";
        return $"PERIODO {ini:dd/MM/yyyy} A {fim:dd/MM/yyyy} {dias} DIAS";
    }

    /// <summary>
    /// Gera CSV das férias no layout Sienge com obs
    /// "REF. A FERIAS {MM/AAAA} - NOME [- PERIODO ini A fim dias DIAS]".
    /// Sem compRef, mantém o legado "REF. A FERIAS - NOME ...".
    /// </summary>
    public static string GerarCsvFerias(
        List<(int Centro, string Nome, decimal Valor, DateTime IniGozo, DateTime FimGozo, int Dias)> linhas,
        string vencimento, string verba, string credorCodigo, string credorNome,
        string competenciaDoc, string obra = "", string unidade = "", string itemOrcamento = "", string departamento = "",
        bool numerarDoc = false,
        IReadOnlyList<(string G, string H, string I, string J)>? apropriacoes = null,
        string compRef = "", string extra = "")
    {
        var sb = new System.Text.StringBuilder();
        int i = 1, idx = 0;
        foreach (var l in linhas)
        {
            var ap = (apropriacoes != null && idx < apropriacoes.Count)
                ? apropriacoes[idx]
                : (G: obra, H: unidade, I: itemOrcamento, J: departamento);
            idx++;
            var cc = CentroCsv(l.Centro).ToString("D4");
            var valor = l.Valor.ToString("0.00", CultureInfo.InvariantCulture);
            var per = PeriodoFerias(l.IniGozo, l.FimGozo, l.Dias);
            var obs = compRef.Trim() != ""
                ? ObsRef("FERIAS", compRef, l.Nome, per, extra)
                : (string.IsNullOrEmpty(per) ? $"REF. A FERIAS - {l.Nome}" : $"REF. A FERIAS - {l.Nome} - {per}");
            var docLinha = DocLinha(competenciaDoc, numerarDoc, i);
            sb.AppendLine(LinhaCsv(verba, cc, credorCodigo, credorNome, valor, vencimento, ap.G, ap.H, ap.I, ap.J, docLinha, obs));
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Líquido da rescisão: proventos − descontos que compõem o líquido
    /// (COMPOE_LIQUIDO=1; exclui os eventos virtuais 51/8517 e as linhas
    /// informativas como DEPENDENTE IRRF e FGTS).
    private const string LiquidoRescisaoSql =
        "(SELECT ISNULL(SUM(m.valor_cal), 0) FROM bethadba.fomovto m JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos WHERE m.codi_emp = r.codi_emp AND m.i_calculos = r.i_calculos AND m.prov_desc = 'P' AND ev.COMPOE_LIQUIDO = 1) - " +
        "(SELECT ISNULL(SUM(m.valor_cal), 0) FROM bethadba.fomovto m JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos WHERE m.codi_emp = r.codi_emp AND m.i_calculos = r.i_calculos AND m.prov_desc = 'D' AND ev.COMPOE_LIQUIDO = 1 AND m.i_eventos NOT IN (51, 8517))";

    /// Rescisões por empregado num período (analítico) - base = líquido (fomovto P − D).
    /// Dirigido por forescisoes, incluindo rescisões SEM guia GRFC (ex.: pedido de
    /// demissão sem multa, sem FGTS a recolher). O período usa a data da rescisão
    /// (forescisoes.demissao, com fallback para a data de pagamento); o centro vem
    /// de foempregados. Retorna (Centro, NomeEmpregado, Empregado, Valor) por pessoa.
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        ListarRescisaoAnalitica(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), r.i_empregados, " +
            "ROUND(" + LiquidoRescisaoSql + ", 2) " +
            "FROM bethadba.forescisoes r " +
            "LEFT JOIN bethadba.foempregados e ON r.codi_emp = e.codi_emp AND r.i_empregados = e.i_empregados " +
            "WHERE r.codi_emp = " + DbService.Empresa + " AND ISNULL(r.demissao, r.data_pagto) >= ? AND ISNULL(r.demissao, r.data_pagto) <= ? " +
            "AND (" + LiquidoRescisaoSql + ") > 0 " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            lista.Add((cc, nome, emp, val));
        }
        return lista;
    }

    /// <summary>
    /// Rescisões por centro (completo) num período - base = líquido (fomovto P − D).
    /// Dirigido por forescisoes, incluindo rescisões SEM guia GRFC (mesmo critério
    /// do analítico); período = data da rescisão (demissao, fallback data de pagamento).
    /// Retorna (Centro, Nome, Empregados, Total).
    /// </summary>
    public List<(int Centro, string Nome, int Empregados, decimal Total)>
        ResumoRescisaoCentros(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(DISTINCT r.i_empregados), " +
            "ROUND(SUM(CASE WHEN m.prov_desc = 'P' AND ev.COMPOE_LIQUIDO = 1 THEN m.valor_cal ELSE 0 END) - " +
            "SUM(CASE WHEN m.prov_desc = 'D' AND ev.COMPOE_LIQUIDO = 1 AND m.i_eventos NOT IN (51, 8517) THEN m.valor_cal ELSE 0 END), 2) " +
            "FROM bethadba.forescisoes r " +
            "JOIN bethadba.fomovto m ON m.codi_emp = r.codi_emp AND m.i_calculos = r.i_calculos " +
            "JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON r.codi_emp = e.codi_emp AND r.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE r.codi_emp = " + DbService.Empresa + " AND ISNULL(r.demissao, r.data_pagto) >= ? AND ISNULL(r.demissao, r.data_pagto) <= ? " +
            "GROUP BY e.i_ccustos, c.nome " +
            "HAVING (SUM(CASE WHEN m.prov_desc = 'P' AND ev.COMPOE_LIQUIDO = 1 THEN m.valor_cal ELSE 0 END) - " +
            "SUM(CASE WHEN m.prov_desc = 'D' AND ev.COMPOE_LIQUIDO = 1 AND m.i_eventos NOT IN (51, 8517) THEN m.valor_cal ELSE 0 END)) > 0 " +
            "ORDER BY e.i_ccustos", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal tot = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            lista.Add((cc, nome, emp, tot));
        }
        return lista;
    }

    /// <summary>Total líquido da folha da competência (tipo_process 11), mesma base do CSV.</summary>
    public decimal TotalLiquidoFolha(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT SUM(f.liquido) FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>
    /// Guia por funcionário (analítico) para INSS/FGTS/IRRF usando as classificações de fomovto.
    /// classe: 12 = INSS, 13 = IRRF, 14 = FGTS.
    /// Retorna (Centro, NomeEmpregado, Empregado, Valor).
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        GuiaAnaliticoPorClasse(OdbcConnection conn, string comp, int classe)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), m.i_empregados, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
            "AND m.tipo_proces = 11 AND ev.classificacao = ? " +
            "GROUP BY e.i_ccustos, e.nome, m.i_empregados " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", sql);
        cmd.Parameters.AddWithValue("fim", sql);
        cmd.Parameters.AddWithValue("cls", classe);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            if (val != 0)
                lista.Add((cc, nome, emp, val));
        }
        return lista;
    }

    /// <summary>
    /// Guia por funcionário (analítico) somando eventos específicos do fomovto
    /// (ex.: 900 = Pensão Alimentícia mensal), prov_desc D, tipo 11, na competência.
    /// Retorna (Centro, NomeEmpregado, Empregado, Valor).
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        GuiaAnaliticoPorEvento(OdbcConnection conn, string comp, params int[] eventos)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        string filtro = string.Join(",", eventos);
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), m.i_empregados, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
            "AND m.tipo_proces = 11 AND m.prov_desc = 'D' AND m.i_eventos IN (" + filtro + ") " +
            "GROUP BY e.i_ccustos, e.nome, m.i_empregados " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", sql);
        cmd.Parameters.AddWithValue("fim", sql);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            if (val != 0) lista.Add((cc, nome, emp, val));
        }
        return lista;
    }

    /// <summary>
    /// Guia por funcionário (analítico) somando um tipo de processo do fomovto
    /// (ex.: 51 = 13º Adiantamento), líquido P − D, na competência.
    /// Retorna (Centro, NomeEmpregado, Empregado, Valor).
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        GuiaAnaliticoPorTipoProcesso(OdbcConnection conn, string comp, int tipo)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), m.i_empregados, " +
            "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal WHEN m.prov_desc = 'D' THEN -m.valor_cal ELSE 0 END),2) " +
            "FROM bethadba.fomovto m " +
            "JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
            "AND m.tipo_proces = ? AND ev.COMPOE_LIQUIDO = 1 " +
            "GROUP BY e.i_ccustos, e.nome, m.i_empregados " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", sql);
        cmd.Parameters.AddWithValue("fim", sql);
        cmd.Parameters.AddWithValue("tipo", tipo);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            if (val != 0) lista.Add((cc, nome, emp, val));
        }
        return lista;
    }

    /// <summary>
    /// Guia de IRRF por funcionário a partir do cálculo oficial do Domínio
    /// (FOCALCIRRF_EMPREGADOS, periodo_inicio = competência): é o mesmo valor
    /// que o Domínio mostra no cálculo da guia (focalcirrf) por empregado.
    /// O centro vem de FOBASES.i_ccustos da competência (mesma fonte do
    /// relatório "Relação das Bases do IRRF" do Domínio), com fallback para
    /// foempregados.i_ccustos (cadastro atual) quando não há linha de base —
    /// resolve transferências feitas depois da competência (ex.: 09/2026:
    /// empregado em 178 na base, já em 544 no cadastro).
    /// Quando não há cálculo gravado para a competência, cai para o fomovto
    /// (classificacao 13, tipo 11).
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        GuiaIrrfAnalitico(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<(int, string, int, decimal)>();
        using (var cmd = new OdbcCommand(
            "SELECT ISNULL(NULLIF(b.i_ccustos,0), e.i_ccustos), TRIM(e.nome), g.i_empregados, ROUND(SUM(g.valor),2) " +
            "FROM bethadba.FOCALCIRRF_EMPREGADOS g " +
            "JOIN bethadba.foempregados e ON g.codi_emp = e.codi_emp AND g.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.FOBASES b ON b.codi_emp = g.codi_emp AND b.i_empregados = g.i_empregados " +
            "AND b.competencia = g.periodo_inicio AND b.tipo_process = 11 " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.periodo_inicio = ? " +
            "GROUP BY ISNULL(NULLIF(b.i_ccustos,0), e.i_ccustos), e.nome, g.i_empregados " +
            "ORDER BY ISNULL(NULLIF(b.i_ccustos,0), e.i_ccustos), e.nome", conn))
        {
            cmd.Parameters.AddWithValue("periodo", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
                int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
                decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
                if (val != 0)
                    lista.Add((cc, nome, emp, val));
            }
        }
        if (lista.Count == 0)
        {
            Logger.Log($"GuiaIrrfAnalitico: sem calculo em FOCALCIRRF_EMPREGADOS ({comp}); usando fomovto classe 13");
            return GuiaAnaliticoPorClasse(conn, comp, 13);
        }
        return lista;
    }

    /// <summary>
    /// Guia analítica por funcionário para eCONSIGNADO (empréstimos) ou GRRF (rescisão).
    /// Retorna (Centro, NomeEmpregado, Empregado, Valor).
    /// Com competência (MM/AAAA), filtra o mês (fomovto acumula meses); sem ela, soma tudo.
    /// classes: classificações a incluir (ex.: 49 e 50 = consignado normal e férias);
    /// sem classes, cai para o filtro por nome "DESC. EMP. CRED. TRAB%".
    /// </summary>
    public List<(int Centro, string NomeEmpregado, int Empregado, decimal Valor)>
        GuiaAnaliticoEmprestimos(OdbcConnection conn, string comp = "", params int[] classes)
    {
        var lista = new List<(int, string, int, decimal)>();
        string filtroClasse = classes.Length > 0
            ? " AND ev.classificacao IN (" + string.Join(",", classes) + ")"
            : " AND ev.nome LIKE 'DESC. EMP. CRED. TRAB%'";
        string filtroComp = "";
        string sql = "";
        if (!string.IsNullOrWhiteSpace(comp))
        {
            sql = CompetenciaParaSql(comp);
            filtroComp = " AND m.data >= ? AND m.data < DATEADD(month,1,?)";
        }
        using var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, TRIM(e.nome), m.i_empregados, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.tipo_proces = 11 " +
            "AND m.prov_desc = 'D'" + filtroClasse + filtroComp +
            " GROUP BY e.i_ccustos, e.nome, m.i_empregados " +
            "ORDER BY e.i_ccustos, e.nome", conn);
        if (filtroComp != "")
        {
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
        }
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int emp = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
            if (val != 0)
                lista.Add((cc, nome, emp, val));
        }
        return lista;
    }

    /// <summary>Valor da guia de INSS (total_guia) da competência, tipo_process 11.</summary>
    public decimal TotalGuiaInssCompetencia(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT SUM(g.total_guia) FROM bethadba.foguiainss g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>Valor da guia de IRRF (focalcirrf.valor) por período/vencimento.</summary>
    public decimal TotalGuiaIrrf(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        using var cmd = new OdbcCommand(
            "SELECT SUM(g.valor) FROM bethadba.focalcirrf g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.vencimento >= ? AND g.vencimento <= ?", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>Valor da guia de FGTS (total_fgts) da competência, tipo_process 11.</summary>
    public decimal TotalGuiaFgts(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT SUM(g.total_fgts) FROM bethadba.fofgtsfilial g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11", conn);
        cmd.Parameters.AddWithValue("competencia", sql);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>Valor da guia de FGTS consignado (crédito do trabalhador) da competência de rescisão.</summary>
    public decimal TotalGuiaFgtsConsignado(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        using var cmd = new OdbcCommand(
            "SELECT SUM(e.VALOR_SALDO_DEVEDOR) FROM bethadba.FOEMPRESTIMOS_CRED_TRAB_RESCISAO e " +
            "WHERE e.CODI_EMP = " + DbService.Empresa + " AND e.COMPETENCIA_RESCISAO >= ? AND e.COMPETENCIA_RESCISAO <= ?", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>
    /// Guias do mês para geração de CSV de guia (1 linha por guia).
    /// Retorna (Descricao, Valor, Vencimento).
    /// </summary>
    public List<(string Descricao, decimal Valor, DateTime Vencimento)>
        ListarGuiasCompetencia(OdbcConnection conn, string comp)
    {
        var lista = new List<(string, decimal, DateTime)>();
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT 'INSS', g.total_guia, g.vencimento FROM bethadba.foguiainss g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11 " +
            "UNION ALL " +
            "SELECT 'FGTS', g.total_fgts, g.vencimento FROM bethadba.fofgtsfilial g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11", conn);
        cmd.Parameters.AddWithValue("c1", sql);
        cmd.Parameters.AddWithValue("c2", sql);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            string desc = Convert.ToString(rd[0]) ?? "";
            decimal val = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
            DateTime ven = rd.IsDBNull(2) ? DateTime.MinValue : Convert.ToDateTime(rd[2]);
            if (val > 0)
                lista.Add((desc, val, ven));
        }
        return lista;
    }


    public Dictionary<int, decimal> TotaisPorClasse(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var dic = new Dictionary<int, decimal>();
        using var cmd = new OdbcCommand(
            "SELECT e.classificacao, SUM(m.valor_cal) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos e ON m.codi_emp = e.codi_emp AND m.i_eventos = e.i_eventos " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month, 1, ?) AND m.tipo_proces = 11 " +
            "GROUP BY e.classificacao", conn);
        cmd.Parameters.AddWithValue("ini", sql);
        cmd.Parameters.AddWithValue("fim", sql);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            if (!rd.IsDBNull(0) && !rd.IsDBNull(1))
            {
                int cls = Convert.ToInt32(rd[0]);
                decimal val = Convert.ToDecimal(rd[1]);
                dic[cls] = val;
            }
        }
        return dic;
    }

    /// <summary>Total das guias de INSS (foguiainss) do mês, tipo_process 11.</summary>
    public decimal TotalGuiasInss(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        using var cmd = new OdbcCommand(
            "SELECT SUM(g.total_guia) FROM bethadba.foguiainss g " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia >= ? AND g.competencia < DATEADD(month, 1, ?) " +
            "AND g.tipo_process = 11", conn);
        cmd.Parameters.AddWithValue("ini", sql);
        cmd.Parameters.AddWithValue("fim", sql);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToDecimal(rd[0]);
        return 0m;
    }

    /// <summary>
    /// Lista as guias GRRF de rescisão (bethadba.foguiagrfc) num período de vencimento.
    /// Valor por empregado = mes_ant_valor + resc_valor + aviso_previo_valor + multa_fgts.
    /// </summary>
    /// <summary>
    /// Mapeia a classificação do evento (fomovto) para a verba da tabela_financeira.
    /// Retorna o código da verba e o plano financeiro correspondente.
    /// </summary>
    public static (int CodigoVerba, string Plano) MapearClasseVerba(int classe)
    {
        // Classificação -> verba da tabela_financeira
        switch (classe)
        {
            case 1: case 2: case 3: case 20: case 21: case 22: case 24:
                return (1, "2.02.01.02"); // salário e proventos
            case 12: return (2, "2.01.02.10"); // INSS
            case 10: case 14: return (58, "2.01.02.11"); // FGTS
            case 5: case 6: case 8: case 11: return (3, "2.01.02.02"); // férias
            case 4: case 7: case 9: return (4, "2.01.02.02"); // rescisão/13º/aviso
            case 13: case 51: case 52: case 53: return (10, "2.01.02.16"); // IRRF
            case 28: return (12, "2.01.02.03"); // vale transporte
            case 25: return (6, "2.01.02.02"); // adiantamento salarial
            case 26: case 27: case 29: case 40: case 17: return (5, "2.01.02.01"); // outros descontos (PLR/plano/pensão)
            case 49: case 50: return (21, "2.01.02.24"); // empréstimo consignado
            default: return (0, "");
        }
    }

    /// <summary>Plano financeiro da folha/13º conforme centro ADM e tipo (integral x adiantamento).</summary>
    public static string PlanoFolha(bool adm, bool adiantamento) =>
        adm
            ? (adiantamento ? "2.02.01.06" : "2.02.01.02")
            : (adiantamento ? "2.01.02.02" : "2.01.02.01");

    /// <summary>Centro ADM: apenas o centro 1 cujo nome é administração
    /// (emp1 = ADMINISTRACAO, emp4 = ENGEMATLOC ADMINISTRACAO). Exclui 9/165/13/49.</summary>
    public static bool CentroEhAdm(int centro, string? nomeCentro)
    {
        if (centro != 1) return false;
        var n = (nomeCentro ?? "").ToUpperInvariant();
        return n.Contains("ADMINISTRA");
    }

    /// <summary>
    /// Plano de uma conta de folha. Integral (salário e 13º integral) x Adiantamento
    /// (férias, rescisão, adto salário, adto 13º). Retorna "" quando não é conta de
    /// folha (INSS/FGTS/IRRF/etc.), para usar o plano fixo de MapearClasseVerba.
    /// </summary>
    public static string PlanoFolhaContabil(int classe, string nomeEvento, bool adm)
    {
        string n = (nomeEvento ?? "").ToUpperInvariant();
        switch (classe)
        {
            case 1: return PlanoFolha(adm, false);                          // salário (integral)
            case 2: case 3: case 20: case 21: case 22: case 24:
                // proventos de salário: integral, salvo se for adiantamento
                return PlanoFolha(adm, n.Contains("ADIANT") || n.Contains("ADTO"));
            case 5: case 6: case 8: case 11: return PlanoFolha(adm, true);  // férias
            case 25: return PlanoFolha(adm, true);                          // desconto adiantamento
            case 4: case 7: case 9:
                {
                    bool adiant = n.Contains("ADIANT") || n.Contains("ADTO")
                               || n.Contains("RESCIS") || n.Contains("AVISO") || n.Contains("FERIAS");
                    return PlanoFolha(adm, adiant);                         // 13º / aviso / rescisão
                }
            default: return "";                                             // demais contas
        }
    }

    /// <summary>
    /// Resumo contábil por centro de custo, agrupado em PROVENTOS / DESCONTOS / ENCARGOS.
    /// </summary>
    public class CentroContabil
    {
        public int Centro { get; set; }
        public string CentroNome { get; set; } = "";
        public int Empregados { get; set; }
        public List<(string Descricao, decimal Valor)> Proventos { get; set; } = new();
        public List<(string Descricao, decimal Valor)> Descontos { get; set; } = new();
        public List<(string Descricao, decimal Valor)> Encargos { get; set; } = new();
        public decimal TotalProventos { get; set; }
        public decimal TotalDescontos { get; set; }
        public decimal TotalEncargos { get; set; }
        /// <summary>Custo total da empresa no centro = proventos + encargos - descontos (ou +, ver negócio).</summary>
        public decimal CustoTotal => TotalProventos + TotalEncargos - TotalDescontos;
    }

    /// <summary>
    /// Monta o resumo contábil por centro de custo da competência.
    /// Agrupa os movimentos por classificação em PROVENTOS (P), DESCONTOS (D) e ENCARGOS (I),
    /// e soma o líquido da folha como provento principal.
    /// </summary>
    public List<CentroContabil> ResumoContabilCentros(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var dic = new Dictionary<int, CentroContabil>();

        // líquido por centro (foliquidosfilepr)
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(DISTINCT f.i_empregados), ROUND(SUM(f.liquido),2) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 " +
            "GROUP BY e.i_ccustos, c.nome ORDER BY e.i_ccustos", conn))
        {
            cmd.Parameters.AddWithValue("c", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                dic[cc] = new CentroContabil
                {
                    Centro = cc,
                    CentroNome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                    Empregados = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]),
                };
            }
        }

        // movimentos por centro agrupados por classificação
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, ev.classificacao, ev.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) AND m.tipo_proces = 11 " +
            "GROUP BY e.i_ccustos, ev.classificacao, ev.nome, m.prov_desc " +
            "ORDER BY e.i_ccustos, m.prov_desc, ev.classificacao", conn))
        {
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                if (!dic.ContainsKey(cc)) continue;
                string nome = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!;
                string prov = rd.IsDBNull(3) ? "" : Convert.ToString(rd[3])!;
                decimal val = rd.IsDBNull(4) ? 0m : Convert.ToDecimal(rd[4]);
                if (val == 0) continue;
                var item = dic[cc];
                if (prov == "D")
                {
                    // descontos: ignora adiantamento (cls 25) e estorno (cls 15) p/ não poluir, mas mantém os demais
                    item.Descontos.Add((nome, Math.Abs(val)));
                    item.TotalDescontos += Math.Abs(val);
                }
                else if (prov == "I")
                {
                    item.Encargos.Add((nome, val));
                    item.TotalEncargos += val;
                }
                else // P
                {
                    item.Proventos.Add((nome, val));
                    item.TotalProventos += val;
                }
            }
        }

        return dic.Values.OrderBy(c => c.Centro).ToList();
    }

    /// <summary>Conta contábil com débito/crédito de um centro de custo.</summary>
    public class RazaoConta
    {
        public string Plano { get; set; } = "";
        public int CodigoVerba { get; set; }
        public string Descricao { get; set; } = "";
        public decimal Debito { get; set; }
        public decimal Credito { get; set; }
        public decimal Saldo => Debito - Credito;
    }

    /// <summary>Razão contábil de todas as contas por centro de custo.</summary>
    public class RazaoCentro
    {
        public int Centro { get; set; }
        public string CentroNome { get; set; } = "";
        public int Empregados { get; set; }
        public List<RazaoConta> Contas { get; set; } = new();
        public decimal TotalDebito { get; set; }
        public decimal TotalCredito { get; set; }
    }

    /// <summary>
    /// Monta a razão contábil por centro de custo: débito (proventos+encargos) e crédito
    /// (descontos/deduções) por conta do plano financeiro, mapeando as classificações de fomovto
    /// para a tabela_financeira.
    /// </summary>
    public List<RazaoCentro> ResumoRazaoContabil(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var dic = new Dictionary<int, RazaoCentro>();

        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(DISTINCT f.i_empregados) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 " +
            "GROUP BY e.i_ccustos, c.nome ORDER BY e.i_ccustos", conn))
        {
            cmd.Parameters.AddWithValue("c", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                dic[cc] = new RazaoCentro
                {
                    Centro = cc,
                    CentroNome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                    Empregados = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]),
                };
            }
        }

        // líquido principal (verba 1)
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, ROUND(SUM(f.liquido),2) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 " +
            "GROUP BY e.i_ccustos", conn))
        {
            cmd.Parameters.AddWithValue("c", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                if (!dic.ContainsKey(cc)) continue;
                decimal liq = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
                var planoLiq = PlanoFolha(CentroEhAdm(cc, dic[cc].CentroNome), false);
                var conta = dic[cc].Contas.FirstOrDefault(a => a.CodigoVerba == 1 && a.Plano == planoLiq);
                if (conta == null)
                {
                    conta = new RazaoConta { CodigoVerba = 1, Plano = planoLiq, Descricao = "SALARIO CONTRATUAL / LIQUIDO" };
                    dic[cc].Contas.Add(conta);
                }
                conta.Debito += liq;
                dic[cc].TotalDebito += liq;
            }
        }

        // movimentos por classificação -> conta
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, ev.classificacao, ev.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) AND m.tipo_proces = 11 " +
            "GROUP BY e.i_ccustos, ev.classificacao, ev.nome, m.prov_desc " +
            "ORDER BY e.i_ccustos, ev.classificacao", conn))
        {
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                if (!dic.ContainsKey(cc)) continue;
                int classe = rd.IsDBNull(1) ? 0 : Convert.ToInt32(rd[1]);
                string nome = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!;
                string prov = rd.IsDBNull(3) ? "" : Convert.ToString(rd[3])!;
                decimal val = rd.IsDBNull(4) ? 0m : Convert.ToDecimal(rd[4]);
                if (val == 0) continue;

                var (codVerba, plano) = MapearClasseVerba(classe);
                string planoFolha = PlanoFolhaContabil(classe, nome, CentroEhAdm(cc, dic[cc].CentroNome));
                if (planoFolha != "") plano = planoFolha;
                var verba = VerbaFinanceira.PorCodigo(codVerba == 0 ? 1 : codVerba);
                var conta = dic[cc].Contas.FirstOrDefault(a => a.CodigoVerba == codVerba && a.Plano == plano);
                if (conta == null)
                {
                    conta = new RazaoConta
                    {
                        CodigoVerba = codVerba,
                        Plano = plano,
                        Descricao = verba.Descricao,
                    };
                    dic[cc].Contas.Add(conta);
                }
                // débito: proventos e encargos; crédito: descontos
                // Proventos de salário (cls 1) não somam débito (já coberto pelo líquido da folha).
                if (prov == "D")
                {
                    conta.Credito += Math.Abs(val);
                    dic[cc].TotalCredito += Math.Abs(val);
                }
                else if (classe == 1)
                {
                    // salário já contabilizado pelo líquido; não soma de novo
                }
                else
                {
                    conta.Debito += Math.Abs(val);
                    dic[cc].TotalDebito += Math.Abs(val);
                }
            }
        }

        var lista = dic.Values.OrderBy(c => c.Centro).ToList();
        foreach (var c in lista)
        {
            c.Contas = c.Contas.OrderBy(a => a.Plano).ThenBy(a => a.CodigoVerba).ToList();
            // remove duplicatas (mesma verba soma) e contas sem verba mapeada
            c.Contas = c.Contas.Where(a => a.CodigoVerba > 0)
                .GroupBy(a => a.CodigoVerba + "|" + a.Plano)
                .Select(g => new RazaoConta
                {
                    Plano = g.First().Plano,
                    CodigoVerba = g.Key.Split('|')[0] == "" ? 0 : int.Parse(g.Key.Split('|')[0]),
                    Descricao = g.First().Descricao,
                    Debito = g.Sum(x => x.Debito),
                    Credito = g.Sum(x => x.Credito),
                }).OrderBy(a => a.Plano).ThenBy(a => a.CodigoVerba).ToList();
        }
        return lista;
    }

    /// <summary>Resumo por centro de custo e por verba (classificação) da competência.</summary>
    public class CentroVerbaResumo
    {
        public int Centro { get; set; }
        public string CentroNome { get; set; } = "";
        public int Empregados { get; set; }
        public List<(string Descricao, decimal Valor)> Verbas { get; set; } = new();
        public decimal Total { get; set; }
    }

    /// <summary>
    /// Monta o resumo por centro de custo e por verba (classificação do evento) da competência.
    /// Considera o líquido por centro (foliquidosfilepr) + as verbas de fomovto por classificação.
    /// </summary>
    public List<CentroVerbaResumo> ResumoCentrosVerbas(OdbcConnection conn, string comp)
    {
        var sql = CompetenciaParaSql(comp);
        var dic = new Dictionary<int, CentroVerbaResumo>();

        // funcionários por centro (para contar empregados e ter o nome)
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, c.nome, COUNT(DISTINCT f.i_empregados) " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "LEFT JOIN bethadba.foccustos c ON e.codi_emp = c.codi_emp AND e.i_ccustos = c.i_ccustos " +
            "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 " +
            "GROUP BY e.i_ccustos, c.nome ORDER BY e.i_ccustos", conn))
        {
            cmd.Parameters.AddWithValue("c", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                var item = new CentroVerbaResumo
                {
                    Centro = cc,
                    CentroNome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                    Empregados = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]),
                };
                dic[cc] = item;
            }
        }

        // verbas por centro (classificação do evento) - soma líquido para proventes/descontos
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, ev.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
            "FROM bethadba.fomovto m " +
            "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
            "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
            "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) AND m.tipo_proces = 11 " +
            "GROUP BY e.i_ccustos, ev.nome, m.prov_desc " +
            "ORDER BY e.i_ccustos, ev.nome", conn))
        {
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                int cc = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                if (!dic.ContainsKey(cc)) continue;
                string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
                string prov = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!;
                decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
                if (val == 0) continue;
                // Ignora adiantamento/estorno para não inflar; soma o restante como verba
                string rotulo = prov == "D" ? "- " + nome : nome;
                dic[cc].Verbas.Add((rotulo, val));
                dic[cc].Total += prov == "D" ? -val : val;
            }
        }

        return dic.Values.OrderBy(c => c.Centro).ToList();
    }

    public string NomeCentroCusto(OdbcConnection conn, int centro)
    {
        using var cmd = new OdbcCommand(
            "SELECT nome FROM bethadba.foccustos WHERE codi_emp = " + DbService.Empresa + " AND i_ccustos = ?", conn);
        cmd.Parameters.AddWithValue("cc", centro);
        using var rd = cmd.ExecuteReader();
        if (rd.Read() && !rd.IsDBNull(0))
            return Convert.ToString(rd[0]) ?? "";
        return centro.ToString();
    }

    /// <summary>
    /// Dados dos centros no Domínio para o relatório Domínio x Sienge:
    /// (Centro, Nome, Funcs, PrimeiroMov, UltimoMov). Movimento = min/max entre
    /// folha (competência), férias e rescisões (pagamento), pelo centro atual.
    /// </summary>
    public List<(int Centro, string Nome, int Funcs, DateTime PrimeiroMov, DateTime UltimoMov)>
        DadosCentrosDominio(OdbcConnection conn)
    {
        var mapa = new Dictionary<int, (string Nome, int Funcs, DateTime Primeiro, DateTime Ultimo)>();
        using (var cmd = new OdbcCommand(
            "SELECT c.i_ccustos, TRIM(c.nome) FROM bethadba.foccustos c " +
            "WHERE c.codi_emp = " + DbService.Empresa + " ORDER BY c.i_ccustos", conn))
        using (var rd = cmd.ExecuteReader())
            while (rd.Read())
                mapa[Convert.ToInt32(rd[0])] = (rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                    0, DateTime.MinValue, DateTime.MinValue);
        using (var cmd = new OdbcCommand(
            "SELECT e.i_ccustos, COUNT(*) FROM bethadba.foempregados e " +
            "WHERE e.codi_emp = " + DbService.Empresa + " GROUP BY e.i_ccustos", conn))
        using (var rd = cmd.ExecuteReader())
            while (rd.Read())
            {
                int cc = Convert.ToInt32(rd[0]);
                if (mapa.TryGetValue(cc, out var v)) mapa[cc] = (v.Nome, Convert.ToInt32(rd[1]), v.Primeiro, v.Ultimo);
            }
        using (var cmd = new OdbcCommand(
            "SELECT x.centro, MIN(x.d), MAX(x.d) FROM (" +
            "SELECT e.i_ccustos AS centro, l.competencia AS d " +
            "FROM bethadba.foliquidosfilepr f " +
            "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
            "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
            "WHERE f.codi_emp = " + DbService.Empresa + " AND l.competencia IS NOT NULL AND e.i_ccustos IS NOT NULL " +
            "UNION ALL " +
            "SELECT e.i_ccustos, o.DATA_PAGTO " +
            "FROM bethadba.FOFERIAS o " +
            "LEFT JOIN bethadba.foempregados e ON o.CODI_EMP = e.codi_emp AND o.I_EMPREGADOS = e.i_empregados " +
            "WHERE o.CODI_EMP = " + DbService.Empresa + " AND o.DATA_PAGTO IS NOT NULL AND e.i_ccustos IS NOT NULL " +
            "UNION ALL " +
            "SELECT e.i_ccustos, r.data_pagto " +
            "FROM bethadba.forescisoes r " +
            "LEFT JOIN bethadba.foempregados e ON r.codi_emp = e.codi_emp AND r.i_empregados = e.i_empregados " +
            "WHERE r.codi_emp = " + DbService.Empresa + " AND r.data_pagto IS NOT NULL AND e.i_ccustos IS NOT NULL" +
            ") AS x GROUP BY x.centro", conn))
        using (var rd = cmd.ExecuteReader())
            while (rd.Read())
            {
                int cc = Convert.ToInt32(rd[0]);
                DateTime ini = rd.IsDBNull(1) ? DateTime.MinValue : Convert.ToDateTime(rd[1]);
                DateTime fim = rd.IsDBNull(2) ? DateTime.MinValue : Convert.ToDateTime(rd[2]);
                if (mapa.TryGetValue(cc, out var v)) mapa[cc] = (v.Nome, v.Funcs, ini, fim);
            }
        return mapa.OrderBy(k => k.Key)
            .Select(k => (k.Key, k.Value.Nome, k.Value.Funcs, k.Value.Primeiro, k.Value.Ultimo))
            .ToList();
    }

    /// <summary>Detalhamento completo de um funcionário para o relatório por centro (layout Extrato Mensal Sienge).</summary>
    public class FuncionarioDetalhe
    {
        public int Empregado { get; set; }
        public string Nome { get; set; } = "";
        public int Centro { get; set; }
        public decimal Liquido { get; set; }
        // dados cadastrais
        public string Vinculo { get; set; } = "";
        public string Cargo { get; set; } = "";
        public string Situacao { get; set; } = "";
        public string Cbo { get; set; } = "";
        public string Cpf { get; set; } = "";
        public int Departamento { get; set; }
        public int Filial { get; set; }
        public DateTime DataAdmissao { get; set; }
        public decimal HorasMes { get; set; }
        public decimal Salario { get; set; }
        public int Nd { get; set; }
        // proventos e descontos detalhados
        public List<LinhaEvento> Linhas { get; set; } = new();
        public decimal TotalProventos { get; set; }
        public decimal TotalDescontos { get; set; }
        // bases
        public decimal BaseInss { get; set; }
        public decimal ExcedenteInss { get; set; }
        public decimal BaseFgts { get; set; }
        public decimal ValorFgts { get; set; }
        public decimal BaseIrrf { get; set; }
        // emprestimos
        public List<(string Descricao, decimal Valor, int Parcelas, string Contrato)> Emprestimos { get; set; } = new();
        public decimal TotalEmprestimos { get; set; }
        // encargos por evento
        public decimal Fgts { get; set; }
        public decimal Inss { get; set; }
        public decimal Irrf { get; set; }
    }

    /// <summary>Uma linha de evento (provento/desconto/encargo) no extrato mensal.</summary>
    public class LinhaEvento
    {
        public int CodigoEvento { get; set; }
        public string NomeEvento { get; set; } = "";
        public string ProvDesc { get; set; } = "";
        public decimal Horas { get; set; }
        public decimal Valor { get; set; }
    }

    /// <summary>Resumo por rubrica (consolidado de todas as verbas do centro).</summary>
    public class RubricaResumo
    {
        public int CodigoEvento { get; set; }
        public string NomeEvento { get; set; } = "";
        public string ProvDesc { get; set; } = "";
        public decimal Horas { get; set; }
        public decimal Valor { get; set; }
    }

    /// <summary>Resumo das bases tributárias e situações do centro.</summary>
    public class ResumoBases
    {
        public int NumEmpregados { get; set; }
        public int NumEstagiarios { get; set; }
        public int Trabalhando { get; set; }
        public int Demitido { get; set; }
        public int Afastado { get; set; }
        public int Admissoes { get; set; }
        public decimal SalarioContribEmpregados { get; set; }
        public decimal SalarioContribContribuintes { get; set; }
        public decimal BaseTotalInss { get; set; }
        public decimal TotalInss { get; set; }
        public decimal BaseIrrfMensal { get; set; }
        public decimal ValorIrrfMensal { get; set; }
        public decimal BaseFgts { get; set; }
        public decimal ValorFgts { get; set; }
        public decimal BaseFgtsAprendiz { get; set; }
        public decimal ValorFgtsAprendiz { get; set; }
        public decimal Proventos { get; set; }
        public decimal Descontos { get; set; }
        public decimal Liquido { get; set; }
    }

    /// <summary>
    /// Monta o detalhamento completo por funcionário de um centro no layout do Extrato Mensal Sienge.
    /// Dados cadastrais de foempregados; eventos de fomovto (cada linha); empréstimos de FOEMPRESTIMOS_CONSIGNADOS.
    /// </summary>
    public List<FuncionarioDetalhe> DetalhamentoPorFuncionario(OdbcConnection conn, string comp, int centro = -1)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<FuncionarioDetalhe>();

        // Tenta buscar dados cadastrais expandidos; se der erro (coluna não existe), usa a query básica
        bool temDadosCadastrais = false;
        try
        {
            var sqlFunc = "SELECT e.i_empregados, TRIM(e.nome), e.i_ccustos, ROUND(f.liquido,2), " +
                "e.vinculo, e.i_cargos, e.cpf, e.i_depto, e.i_filiais, " +
                "e.admissao, e.horas_mes, e.salario " +
                "FROM bethadba.foliquidosfilepr f " +
                "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
                "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
                "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 AND ROUND(f.liquido,2) > 0";
            if (centro > 0) sqlFunc += " AND e.i_ccustos = ?";
            sqlFunc += " ORDER BY e.nome";

            using (var cmd = new OdbcCommand(sqlFunc, conn))
            {
                cmd.Parameters.AddWithValue("c", sql);
                if (centro > 0) cmd.Parameters.AddWithValue("cc", centro);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    lista.Add(new FuncionarioDetalhe
                    {
                        Empregado = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]),
                        Nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                        Centro = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]),
                        Liquido = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]),
                        Vinculo = rd.IsDBNull(4) ? "" : Convert.ToString(rd[4])!,
                        Cargo = rd.IsDBNull(5) ? "" : Convert.ToString(rd[5])!,
                        Cpf = rd.IsDBNull(6) ? "" : Convert.ToString(rd[6])!,
                        Departamento = rd.IsDBNull(7) ? 0 : Convert.ToInt32(rd[7]),
                        Filial = rd.IsDBNull(8) ? 0 : Convert.ToInt32(rd[8]),
                        DataAdmissao = rd.IsDBNull(9) ? DateTime.MinValue : Convert.ToDateTime(rd[9]),
                        HorasMes = rd.IsDBNull(10) ? 0m : Convert.ToDecimal(rd[10]),
                        Salario = rd.IsDBNull(11) ? 0m : Convert.ToDecimal(rd[11]),
                    });
                }
            }
            temDadosCadastrais = lista.Count > 0;
        }
        catch
        {
            lista.Clear();
        }

        // Fallback: query básica se a expandida falhou
        if (!temDadosCadastrais)
        {
            var sqlFunc2 = "SELECT e.i_empregados, TRIM(e.nome), e.i_ccustos, ROUND(f.liquido,2) " +
                "FROM bethadba.foliquidosfilepr f " +
                "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
                "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
                "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 AND ROUND(f.liquido,2) > 0";
            if (centro > 0) sqlFunc2 += " AND e.i_ccustos = ?";
            sqlFunc2 += " ORDER BY e.nome";

            using (var cmd = new OdbcCommand(sqlFunc2, conn))
            {
                cmd.Parameters.AddWithValue("c", sql);
                if (centro > 0) cmd.Parameters.AddWithValue("cc", centro);
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    lista.Add(new FuncionarioDetalhe
                    {
                        Empregado = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]),
                        Nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                        Centro = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]),
                        Liquido = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]),
                    });
                }
            }
        }

        foreach (var f in lista)
        {
            // cada linha de evento (provento/desconto/encargo) com código, horas e valor
            try
            {
                using var cmd = new OdbcCommand(
                    "SELECT m.i_eventos, e.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
                    "FROM bethadba.fomovto m " +
                    "LEFT JOIN bethadba.foeventos e ON m.codi_emp = e.codi_emp AND m.i_eventos = e.i_eventos " +
                    "WHERE m.codi_emp = " + DbService.Empresa + " AND m.i_empregados = ? AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                    "AND m.tipo_proces = 11 " +
                    "GROUP BY m.i_eventos, e.nome, m.prov_desc " +
                    "ORDER BY m.prov_desc, m.i_eventos", conn);
                cmd.Parameters.AddWithValue("emp", f.Empregado);
                cmd.Parameters.AddWithValue("ini", sql);
                cmd.Parameters.AddWithValue("fim", sql);
                using (var rd = cmd.ExecuteReader())
                {
                    while (rd.Read())
                    {
                        int codEvt = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                        string nomeEvt = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
                        string prov = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!;
                        decimal val = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]);
                        f.Linhas.Add(new LinhaEvento
                        {
                            CodigoEvento = codEvt,
                            NomeEvento = nomeEvt,
                            ProvDesc = prov,
                            Horas = 0,
                            Valor = val,
                        });
                        if (prov == "P") f.TotalProventos += val;
                        else if (prov == "D") f.TotalDescontos += val;
                        else if (prov == "I")
                        {
                            if (nomeEvt.Contains("F.G.T.S", StringComparison.OrdinalIgnoreCase) || nomeEvt.Contains("FGTS", StringComparison.OrdinalIgnoreCase))
                                f.Fgts += val;
                            else if (nomeEvt.Contains("I.N.S.S", StringComparison.OrdinalIgnoreCase))
                                f.Inss += val;
                            else if (nomeEvt.Contains("IMPOSTO", StringComparison.OrdinalIgnoreCase) || nomeEvt.Contains("IRRF", StringComparison.OrdinalIgnoreCase))
                                f.Irrf += val;
                        }
                    }
                }
            }
            catch
            {
                // se a query com horas falhar, usa a sem horas
                try
                {
                    using var cmd2 = new OdbcCommand(
                        "SELECT m.i_eventos, e.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
                        "FROM bethadba.fomovto m " +
                        "LEFT JOIN bethadba.foeventos e ON m.codi_emp = e.codi_emp AND m.i_eventos = e.i_eventos " +
                        "WHERE m.codi_emp = " + DbService.Empresa + " AND m.i_empregados = ? AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                        "AND m.tipo_proces = 11 " +
                        "GROUP BY m.i_eventos, e.nome, m.prov_desc " +
                        "ORDER BY m.prov_desc, m.i_eventos", conn);
                    cmd2.Parameters.AddWithValue("emp", f.Empregado);
                    cmd2.Parameters.AddWithValue("ini", sql);
                    cmd2.Parameters.AddWithValue("fim", sql);
                    using (var rd2 = cmd2.ExecuteReader())
                    {
                        while (rd2.Read())
                        {
                            int codEvt = rd2.IsDBNull(0) ? 0 : Convert.ToInt32(rd2[0]);
                            string nomeEvt = rd2.IsDBNull(1) ? "" : Convert.ToString(rd2[1])!;
                            string prov = rd2.IsDBNull(2) ? "" : Convert.ToString(rd2[2])!;
                            decimal val = rd2.IsDBNull(3) ? 0m : Convert.ToDecimal(rd2[3]);
                            f.Linhas.Add(new LinhaEvento
                            {
                                CodigoEvento = codEvt,
                                NomeEvento = nomeEvt,
                                ProvDesc = prov,
                                Horas = 0,
                                Valor = val,
                            });
                            if (prov == "P") f.TotalProventos += val;
                            else if (prov == "D") f.TotalDescontos += val;
                            else if (prov == "I")
                            {
                                if (nomeEvt.Contains("FGTS", StringComparison.OrdinalIgnoreCase))
                                    f.Fgts += val;
                                else if (nomeEvt.Contains("I.N.S.S", StringComparison.OrdinalIgnoreCase))
                                    f.Inss += val;
                                else if (nomeEvt.Contains("IMPOSTO", StringComparison.OrdinalIgnoreCase) || nomeEvt.Contains("IRRF", StringComparison.OrdinalIgnoreCase))
                                    f.Irrf += val;
                            }
                        }
                    }
                }
                catch { }
            }

            // bases por funcionário (Base INSS, Base FGTS, Base IRRF)
            try
            {
                using var cmdBase = new OdbcCommand(
                    "SELECT " +
                    "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2), " +
                    "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2), " +
                    "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2) " +
                    "FROM bethadba.fomovto m " +
                    "WHERE m.codi_emp = " + DbService.Empresa + " AND m.i_empregados = ? AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                    "AND m.tipo_proces = 11", conn);
                cmdBase.Parameters.AddWithValue("emp", f.Empregado);
                cmdBase.Parameters.AddWithValue("ini", sql);
                cmdBase.Parameters.AddWithValue("fim", sql);
                using (var rdBase = cmdBase.ExecuteReader())
                {
                    if (rdBase.Read())
                    {
                        f.BaseInss = rdBase.IsDBNull(0) ? 0m : Convert.ToDecimal(rdBase[0]);
                        f.BaseFgts = rdBase.IsDBNull(1) ? 0m : Convert.ToDecimal(rdBase[1]);
                        f.BaseIrrf = rdBase.IsDBNull(2) ? 0m : Convert.ToDecimal(rdBase[2]);
                    }
                }
            }
            catch { }

            // Se salário veio zero, tenta pegar do maior provento (salário base)
            if (f.Salario == 0m && f.Linhas.Count > 0)
            {
                var salarioEvt = f.Linhas
                    .Where(l => l.ProvDesc == "P")
                    .OrderByDescending(l => l.Valor)
                    .FirstOrDefault();
                if (salarioEvt != null) f.Salario = salarioEvt.Valor;
            }

            // empréstimos consignados
            using var cmdEmp = new OdbcCommand(
                "SELECT DESCRICAO, ROUND(VALOR,2), QUANTIDADE_PARCELAS, NUMERO_CONTRATO " +
                "FROM bethadba.FOEMPRESTIMOS_CONSIGNADOS " +
                "WHERE CODI_EMP = " + DbService.Empresa + " AND I_EMPREGADOS = ?", conn);
            cmdEmp.Parameters.AddWithValue("emp", f.Empregado);
            using (var rdEmp = cmdEmp.ExecuteReader())
            {
                while (rdEmp.Read())
                {
                    string desc = rdEmp.IsDBNull(0) ? "" : Convert.ToString(rdEmp[0])!;
                    decimal val = rdEmp.IsDBNull(1) ? 0m : Convert.ToDecimal(rdEmp[1]);
                    int par = rdEmp.IsDBNull(2) ? 0 : Convert.ToInt32(rdEmp[2]);
                    string contr = rdEmp.IsDBNull(3) ? "" : Convert.ToString(rdEmp[3])!;
                    f.Emprestimos.Add((desc, val, par, contr));
                    f.TotalEmprestimos += val;
                }
            }
        }
        return lista;
    }

    /// <summary>
    /// Resumo por rubrica: total de horas e valor de cada evento no centro de custo.
    /// </summary>
    public List<RubricaResumo> ResumoPorRubrica(OdbcConnection conn, string comp, int centro)
    {
        var sql = CompetenciaParaSql(comp);
        var lista = new List<RubricaResumo>();
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT m.i_eventos, e.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
                "FROM bethadba.fomovto m " +
                "LEFT JOIN bethadba.foeventos e ON m.codi_emp = e.codi_emp AND m.i_eventos = e.i_eventos " +
                "LEFT JOIN bethadba.foempregados emp ON m.codi_emp = emp.codi_emp AND m.i_empregados = emp.i_empregados " +
                "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                "AND m.tipo_proces = 11 AND emp.i_ccustos = ? " +
                "GROUP BY m.i_eventos, e.nome, m.prov_desc " +
                "ORDER BY m.prov_desc, m.i_eventos", conn);
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                lista.Add(new RubricaResumo
                {
                    CodigoEvento = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]),
                    NomeEvento = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!,
                    ProvDesc = rd.IsDBNull(2) ? "" : Convert.ToString(rd[2])!,
                    Horas = 0,
                    Valor = rd.IsDBNull(3) ? 0m : Convert.ToDecimal(rd[3]),
                });
            }
        }
        catch
        {
            // fallback sem horas
            try
            {
                using var cmd2 = new OdbcCommand(
                    "SELECT m.i_eventos, e.nome, m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
                    "FROM bethadba.fomovto m " +
                    "LEFT JOIN bethadba.foeventos e ON m.codi_emp = e.codi_emp AND m.i_eventos = e.i_eventos " +
                    "LEFT JOIN bethadba.foempregados emp ON m.codi_emp = emp.codi_emp AND m.i_empregados = emp.i_empregados " +
                    "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                    "AND m.tipo_proces = 11 AND emp.i_ccustos = ? " +
                    "GROUP BY m.i_eventos, e.nome, m.prov_desc " +
                    "ORDER BY m.prov_desc, m.i_eventos", conn);
                cmd2.Parameters.AddWithValue("ini", sql);
                cmd2.Parameters.AddWithValue("fim", sql);
                cmd2.Parameters.AddWithValue("cc", centro);
                using var rd2 = cmd2.ExecuteReader();
                while (rd2.Read())
                {
                    lista.Add(new RubricaResumo
                    {
                        CodigoEvento = rd2.IsDBNull(0) ? 0 : Convert.ToInt32(rd2[0]),
                        NomeEvento = rd2.IsDBNull(1) ? "" : Convert.ToString(rd2[1])!,
                        ProvDesc = rd2.IsDBNull(2) ? "" : Convert.ToString(rd2[2])!,
                        Horas = 0,
                        Valor = rd2.IsDBNull(3) ? 0m : Convert.ToDecimal(rd2[3]),
                    });
                }
            }
            catch { }
        }
        return lista;
    }

    /// <summary>
    /// Resumo das bases tributárias e situações do centro de custo.
    /// </summary>
    public ResumoBases ObterResumoBases(OdbcConnection conn, string comp, int centro)
    {
        var sql = CompetenciaParaSql(comp);
        var rb = new ResumoBases();

        // 1) totais do centro (empregados e líquido)
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT COUNT(*), ROUND(SUM(f.liquido),2) " +
                "FROM bethadba.foliquidosfilepr f " +
                "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
                "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
                "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 AND e.i_ccustos = ?", conn);
            cmd.Parameters.AddWithValue("c", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read())
            {
                rb.NumEmpregados = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
                rb.Liquido = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
            }
        }
        catch { Logger.LogErro("ObterResumoBases.totais", new Exception("query totais")); }

        // 2) proventos e descontos totais do centro (via fomovto)
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT m.prov_desc, ROUND(SUM(m.valor_cal),2) " +
                "FROM bethadba.fomovto m " +
                "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
                "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                "AND m.tipo_proces = 11 AND e.i_ccustos = ? " +
                "GROUP BY m.prov_desc", conn);
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                string pd = rd.IsDBNull(0) ? "" : Convert.ToString(rd[0])!;
                decimal val = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
                if (pd == "P") rb.Proventos += val;
                else if (pd == "D") rb.Descontos += val;
            }
        }
        catch { Logger.LogErro("ObterResumoBases.proventos", new Exception("query proventos")); }

        // 3) INSS — tenta tabela foguiainss, senão calcula via fomovto
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT ROUND(SUM(g.total_guia),2) FROM bethadba.foguiainss g " +
                "LEFT JOIN bethadba.foempregados e ON g.codi_emp = e.codi_emp AND g.i_empregados = e.i_empregados " +
                "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11 AND e.i_ccustos = ?", conn);
            cmd.Parameters.AddWithValue("c", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read() && !rd.IsDBNull(0)) rb.TotalInss = Convert.ToDecimal(rd[0]);
        }
        catch
        {
            Logger.Log("ObterResumoBases: tabela foguiainss não encontrada, calculando via fomovto");
            try
            {
                using var cmd2 = new OdbcCommand(
                    "SELECT ROUND(SUM(m.valor_cal),2) FROM bethadba.fomovto m " +
                    "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
                    "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
                    "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                    "AND m.tipo_proces = 11 AND e.i_ccustos = ? " +
                    "AND (UPPER(ev.nome) LIKE '%I.N.S.S%' OR UPPER(ev.nome) LIKE '%INSS%')", conn);
                cmd2.Parameters.AddWithValue("ini", sql);
                cmd2.Parameters.AddWithValue("fim", sql);
                cmd2.Parameters.AddWithValue("cc", centro);
                using var rd2 = cmd2.ExecuteReader();
                if (rd2.Read() && !rd2.IsDBNull(0)) rb.TotalInss = Convert.ToDecimal(rd2[0]);
                Logger.Log($"ObterResumoBases: INSS via fomovto = {rb.TotalInss}");
            }
            catch (Exception ex) { Logger.LogErro("ObterResumoBases.inss_fallback", ex); }
        }

        // 4) FGTS — tenta tabela fofgtsfilial, senão calcula via fomovto
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT ROUND(SUM(g.total_fgts),2) FROM bethadba.fofgtsfilial g " +
                "LEFT JOIN bethadba.foempregados e ON g.codi_emp = e.codi_emp AND g.i_empregados = e.i_empregados " +
                "WHERE g.codi_emp = " + DbService.Empresa + " AND g.competencia = ? AND g.tipo_process = 11 AND e.i_ccustos = ?", conn);
            cmd.Parameters.AddWithValue("c", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read() && !rd.IsDBNull(0)) rb.ValorFgts = Convert.ToDecimal(rd[0]);
        }
        catch
        {
            Logger.Log("ObterResumoBases: tabela fofgtsfilial não encontrada, calculando via fomovto");
            try
            {
                using var cmd2 = new OdbcCommand(
                    "SELECT ROUND(SUM(m.valor_cal),2) FROM bethadba.fomovto m " +
                    "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
                    "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
                    "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                    "AND m.tipo_proces = 11 AND e.i_ccustos = ? " +
                    "AND (UPPER(ev.nome) LIKE '%F.G.T.S%' OR UPPER(ev.nome) LIKE '%FGTS%')", conn);
                cmd2.Parameters.AddWithValue("ini", sql);
                cmd2.Parameters.AddWithValue("fim", sql);
                cmd2.Parameters.AddWithValue("cc", centro);
                using var rd2 = cmd2.ExecuteReader();
                if (rd2.Read() && !rd2.IsDBNull(0)) rb.ValorFgts = Convert.ToDecimal(rd2[0]);
                Logger.Log($"ObterResumoBases: FGTS via fomovto = {rb.ValorFgts}");
            }
            catch (Exception ex) { Logger.LogErro("ObterResumoBases.fgts_fallback", ex); }
        }

        // 5) bases (INSS, FGTS, IRRF) — calcula tudo via fomovto
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT " +
                "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2), " +
                "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2), " +
                "ROUND(SUM(CASE WHEN m.prov_desc = 'P' THEN m.valor_cal ELSE 0 END),2) " +
                "FROM bethadba.fomovto m " +
                "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
                "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                "AND m.tipo_proces = 11 AND e.i_ccustos = ?", conn);
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read())
            {
                rb.SalarioContribEmpregados = rd.IsDBNull(0) ? 0m : Convert.ToDecimal(rd[0]);
                rb.BaseFgts = rd.IsDBNull(1) ? 0m : Convert.ToDecimal(rd[1]);
                rb.BaseIrrfMensal = rd.IsDBNull(2) ? 0m : Convert.ToDecimal(rd[2]);
            }
        }
        catch { Logger.LogErro("ObterResumoBases.bases", new Exception("query bases")); }

        // 6) IRRF total do centro (soma dos descontos com IRRF no nome)
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT ROUND(SUM(m.valor_cal),2) FROM bethadba.fomovto m " +
                "LEFT JOIN bethadba.foeventos ev ON m.codi_emp = ev.codi_emp AND m.i_eventos = ev.i_eventos " +
                "LEFT JOIN bethadba.foempregados e ON m.codi_emp = e.codi_emp AND m.i_empregados = e.i_empregados " +
                "WHERE m.codi_emp = " + DbService.Empresa + " AND m.data >= ? AND m.data < DATEADD(month,1,?) " +
                "AND m.tipo_proces = 11 AND e.i_ccustos = ? " +
                "AND (UPPER(ev.nome) LIKE '%I.R.R.F%' OR UPPER(ev.nome) LIKE '%IRRF%' OR UPPER(ev.nome) LIKE '%IMPOSTO DE RENDA%')", conn);
            cmd.Parameters.AddWithValue("ini", sql);
            cmd.Parameters.AddWithValue("fim", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read() && !rd.IsDBNull(0)) rb.ValorIrrfMensal = Convert.ToDecimal(rd[0]);
            Logger.Log($"ObterResumoBases: IRRF via fomovto = {rb.ValorIrrfMensal}");
        }
        catch (Exception ex) { Logger.LogErro("ObterResumoBases.irrf_fallback", ex); rb.ValorIrrfMensal = rb.Descontos; }

        // 7) situações
        try
        {
            using var cmd = new OdbcCommand(
                "SELECT " +
                "SUM(CASE WHEN f.liquido > 0 THEN 1 ELSE 0 END) " +
                "FROM bethadba.foliquidosfilepr f " +
                "JOIN bethadba.foliquidosfil l ON f.I_LIQUIDOSFIL = l.I_LIQUIDOSFIL " +
                "LEFT JOIN bethadba.foempregados e ON f.codi_emp = e.codi_emp AND f.i_empregados = e.i_empregados " +
                "WHERE l.competencia = ? AND f.codi_emp = " + DbService.Empresa + " AND l.tipo_process = 11 AND e.i_ccustos = ?", conn);
            cmd.Parameters.AddWithValue("c", sql);
            cmd.Parameters.AddWithValue("cc", centro);
            using var rd = cmd.ExecuteReader();
            if (rd.Read() && !rd.IsDBNull(0)) rb.Trabalhando = Convert.ToInt32(rd[0]);
        }
        catch { }

        rb.BaseTotalInss = rb.SalarioContribEmpregados;
        rb.BaseFgtsAprendiz = 0;
        rb.Admissoes = 0;
        rb.Demitido = 0;
        rb.Afastado = 0;
        rb.NumEmpregados = rb.NumEmpregados > 0 ? rb.NumEmpregados : rb.Trabalhando;

        return rb;
    }

    public List<(int IEmpregados, string Nome, int ICcustos, DateTime Vencimento, decimal Valor)>
        ListarGrf(OdbcConnection conn, DateTime ini, DateTime fim)
    {
        var lista = new List<(int, string, int, DateTime, decimal)>();
        using var cmd = new OdbcCommand(
            "SELECT e.i_empregados, TRIM(e.nome), e.i_ccustos, g.vencimento, " +
            "ROUND(g.mes_ant_valor + g.resc_valor + g.aviso_previo_valor + g.multa_fgts, 2) AS valor " +
            "FROM bethadba.foguiagrfc g " +
            "LEFT JOIN bethadba.foempregados e ON g.codi_emp = e.codi_emp AND g.i_empregados = e.i_empregados " +
            "WHERE g.codi_emp = " + DbService.Empresa + " AND g.vencimento >= ? AND g.vencimento <= ? " +
            "AND (g.mes_ant_valor + g.resc_valor + g.aviso_previo_valor + g.multa_fgts) > 0 " +
            "ORDER BY g.vencimento, e.nome", conn);
        cmd.Parameters.AddWithValue("ini", ini);
        cmd.Parameters.AddWithValue("fim", fim);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int emp = rd.IsDBNull(0) ? 0 : Convert.ToInt32(rd[0]);
            string nome = rd.IsDBNull(1) ? "" : Convert.ToString(rd[1])!;
            int cc = rd.IsDBNull(2) ? 0 : Convert.ToInt32(rd[2]);
            DateTime ven = rd.IsDBNull(3) ? DateTime.MinValue : Convert.ToDateTime(rd[3]);
            decimal val = rd.IsDBNull(4) ? 0m : Convert.ToDecimal(rd[4]);
            lista.Add((emp, nome, cc, ven, val));
        }
        return lista;
    }

    /// <summary>
    /// Gera o CSV do lote GRRF no formato da planilha manual, com doc e obs
    /// estilo folha (base RRRRVVVCCCDDMMAA + sequência; obs compacta).
    /// Layout: 59;centro;37;GRRF;valor;vencimento;G;H;I;J;doc;REF. A GRRF MM/AAAA - NOME
    /// B e G/H/I/J vêm da grade por linha (lógica da Folha). O parâmetro centro
    /// é reserva legada (chamadas passam vazio).
    /// </summary>
    public static string GerarCsvGrf(
        List<(int IEmpregados, string Nome, int ICcustos, DateTime Vencimento, decimal Valor)> linhas,
        string centro, DateTime dataLote, string verba = "59",
        IReadOnlyList<(string B, string G, string H, string I, string J)>? apropriacoes = null)
    {
        var sb = new System.Text.StringBuilder();
        string comp = dataLote.ToString("MM/yyyy", CultureInfo.InvariantCulture);
        string docBase = GerarDocBase(59, "37", DateTime.Now, Random.Shared.Next(1000, 10000));
        bool numera = linhas.Count > 1;
        int n = 1, idx = 0;
        foreach (var l in linhas)
        {
            var ap = (apropriacoes != null && idx < apropriacoes.Count)
                ? apropriacoes[idx]
                : (B: "", G: "", H: "", I: "", J: "");
            idx++;
            var bLinha = !string.IsNullOrWhiteSpace(centro) ? centro.Trim() : ap.B;
            var valor = l.Valor.ToString("0.00", CultureInfo.InvariantCulture);
            var venc = l.Vencimento.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var docLinha = numera ? $"{docBase} {n}" : docBase;
            var obs = ObsRef("GRRF", comp, l.Nome);
            sb.AppendLine(LinhaCsv(verba, bLinha, "37", "GRRF", valor, venc, ap.G, ap.H, ap.I, ap.J, docLinha, obs));
            n++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Monta o relatório mensal por verba da tabela_financeira, buscando os valores do mês no banco.
    /// Retorna tupla (Verba, Valor). Verbas sem fonte de valor ficam com 0.
    /// </summary>
    public List<(VerbaFinanceira Verba, decimal Valor)> RelatorioMensalPorVerba(OdbcConnection conn, string comp)
    {
        var liquid = TotalLiquidoFolha(conn, comp);
        var classes = TotaisPorClasse(conn, comp);
        var inss = TotalGuiasInss(conn, comp);

        decimal Cls(params int[] cods) => cods.Sum(c => classes.ContainsKey(c) ? classes[c] : 0m);

        var mapa = new Dictionary<int, decimal>
        {
            // SALARIO CONTRATUAL: líquido da folha (igual ao CSV atual)
            [1] = liquid,
            // INSS: guias oficiais do mês
            [2] = inss,
            // FGTS - NORMAL: classe 14 (I) do fomovto
            [58] = Cls(14),
            // FERIAS: classe 5
            [3] = Cls(5),
            // RESCISAO: não há guia mensal simples; mantém 0
            [4] = 0m,
            // GRRF: mantém 0 (apuração por rescisão)
            [59] = 0m,
            // PLR
            [5] = 0m,
            // SESI / SENAI / SENAI DN / INSS ADM: não individualizados na folha mensal
            [7] = 0m,
            [8] = 0m,
            [20] = 0m,
            [9] = 0m,
            // IRRF 0561: classe 13
            [10] = Cls(13),
            // DARF-DCTFWEB
            [11] = 0m,
            // VALE TRANSPORTE: classe 28
            [12] = Cls(28),
            // ADTO DE SALARIO: classe 25 (adiantamento salarial)
            [6] = Cls(25),
            // Impostos da empresa (PIS/COFINS/IRPJ/CSLL): fora da folha mensal
            [1800] = 0m,
            [1801] = 0m,
            [18021] = 0m,
            [18031] = 0m,
        };

        var lista = new List<(VerbaFinanceira, decimal)>();
        foreach (var v in VerbaFinanceira.Lista())
            lista.Add((v, mapa.ContainsKey(v.Codigo) ? mapa[v.Codigo] : 0m));
        return lista;
    }
}
