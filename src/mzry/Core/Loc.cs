using System.ComponentModel;

namespace Mzry.Core;

/// <summary>
/// Two-language localization (pt-BR default, en). XAML binds with
/// {Binding [key], Source={x:Static core:Loc.I}} and refreshes live when the language changes.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    public const string PtBr = "pt-BR";
    public const string En = "en";

    private string _lang = PtBr;
    public string Language => _lang;
    public System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.GetCultureInfo(_lang == En ? "en-US" : "pt-BR");

    private static readonly Dictionary<string, (string pt, string en)> S = new()
    {
        ["search.hint"] = ("Pesquise no Google ou digite um endereço", "Search Google or type an address"),
        ["empty.hint"] = ("Ctrl + T para começar", "Ctrl + T to start"),
        ["newtab"] = ("Nova guia", "New tab"),
        ["loading"] = ("Carregando…", "Loading…"),
        ["incognito"] = ("Anônimo", "Incognito"),
        ["history"] = ("Histórico da sessão", "Session history"),
        ["history.filter"] = ("Filtrar histórico", "Filter history"),
        ["history.clear"] = ("Limpar tudo", "Clear all"),
        ["history.empty"] = ("Nada por aqui ainda.", "Nothing here yet."),
        ["history.note"] = ("Apagado ao fechar o mzry", "Erased when mzry closes"),
        ["downloads"] = ("Downloads", "Downloads"),
        ["downloads.empty"] = ("Nenhum download nesta sessão.", "No downloads this session."),
        ["dl.cancel"] = ("Cancelar", "Cancel"),
        ["dl.show"] = ("Mostrar no Explorer", "Show in Explorer"),
        ["dl.delete"] = ("Excluir arquivo", "Delete file"),
        ["dl.done"] = ("Concluído", "Completed"),
        ["dl.open"] = ("clique para abrir", "click to open"),
        ["dl.review"] = ("Retido pela verificação de segurança", "Held by a security check"),
        ["dl.cancelled"] = ("Cancelado", "Cancelled"),
        ["dl.failed"] = ("Falhou", "Failed"),
        ["dl.deleted"] = ("Arquivo excluído", "File deleted"),
        ["settings"] = ("Ajustes", "Settings"),
        ["clock"] = ("Página inicial", "Start page"),
        ["start.bg"] = ("Fundo", "Background"),
        ["start.bg.aurora"] = ("Aurora", "Aurora"),
        ["start.bg.image"] = ("Imagem", "Image"),
        ["start.bg.none"] = ("Nenhum", "None"),
        ["start.wall"] = ("Papel de parede", "Wallpaper"),
        ["start.wall.pick"] = ("Escolher…", "Choose…"),
        ["clock.card"] = ("Fundo do relógio", "Clock background"),
        ["clock.font"] = ("Fonte", "Font"),
        ["clock.color"] = ("Cor", "Color"),
        ["clock.size"] = ("Tamanho", "Size"),
        ["clock.format"] = ("Formato", "Format"),
        ["clock.seconds"] = ("Segundos", "Seconds"),
        ["clock.date"] = ("Data", "Date"),
        ["settings.language"] = ("Idioma", "Language"),
        ["settings.sounds"] = ("Sons da interface", "Interface sounds"),
        ["settings.clear"] = ("Dados de sites", "Website data"),
        ["settings.clear.btn"] = ("Limpar", "Clear"),
        ["settings.cleared"] = ("Limpo", "Cleared"),
        ["settings.default"] = ("Navegador padrão", "Default browser"),
        ["settings.default.btn"] = ("Definir…", "Set…"),
        ["settings.default.yes"] = ("É o padrão", "It's the default"),
        ["settings.blocker"] = ("Bloqueador de anúncios", "Ad & tracker blocker"),
        ["settings.blocker.on"] = ("Ativo · {0} regras", "Active · {0} rules"),
        ["settings.blocker.loading"] = ("Carregando listas…", "Loading lists…"),
        ["ctx.openimage"] = ("Abrir imagem em nova guia", "Open image in new tab"),
        ["ctx.saveimage"] = ("Salvar imagem como…", "Save image as…"),
        ["ctx.copy"] = ("Copiar", "Copy"),
        ["win.min"] = ("Minimizar", "Minimize"),
        ["win.max"] = ("Maximizar", "Maximize"),
        ["win.restore"] = ("Restaurar", "Restore"),
        ["win.close"] = ("Fechar", "Close"),
        ["tab.close"] = ("Fechar guia", "Close tab"),
        ["runtime.missing"] = ("O mzry precisa do Microsoft Edge WebView2 Runtime, que não foi encontrado.\n\nAbrir a página oficial de download agora?",
                               "mzry needs the Microsoft Edge WebView2 Runtime, which was not found.\n\nOpen the official download page now?"),
    };

    // Rotating conversational placeholders for the floating search pop-up.
    private static readonly string[] PhrasesPt =
    {
        "qual é a boa?", "o que vamos descobrir?", "manda a pesquisa", "pra onde agora?", "bora explorar?", "curioso com o quê?",
    };
    private static readonly string[] PhrasesEn =
    {
        "what's up?", "what are we finding?", "where to next?", "go on, ask away", "curious about?", "let's explore",
    };

    public IReadOnlyList<string> Phrases => _lang == En ? PhrasesEn : PhrasesPt;

    public string this[string key] => S.TryGetValue(key, out var v) ? (_lang == En ? v.en : v.pt) : key;

    public static string T(string key) => I[key];

    public void SetLanguage(string lang)
    {
        lang = lang == En ? En : PtBr;
        if (lang == _lang) return;
        _lang = lang;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    public event Action? LanguageChanged;
}
