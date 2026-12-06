using Mzry.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Mzry.UI;

/// <summary>
/// The floating New Tab search pop-up. No homepage grid, no trending/external suggestions:
/// suggestions come only from pages visited in this session (per normal/incognito context).
/// </summary>
public sealed class SearchPopup : GlassOverlay
{
    private readonly TextBox _input;
    private readonly Grid _placeholderHost;
    private readonly TextBlock _phA, _phB;
    private TextBlock _phCurrent;
    private int _phraseIndex;
    private readonly DispatcherTimer _rotate;
    private readonly StackPanel _list;
    private readonly Border _sep;
    private readonly List<(Border row, string url)> _rows = new();
    private int _sel = -1;
    private readonly Func<SessionHistory> _history;
    public event Action<string>? Submitted;

    public SearchPopup(Func<SessionHistory> history) : base(blur: true, radius: 20)
    {
        _history = history;
        var root = new StackPanel { Width = 600 };

        var bar = new Grid { Height = 58, Margin = new Thickness(20, 0, 16, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = Icons.Make(Icons.Search, 18, Kit.B("B.Text2"));
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 14, 0);
        bar.Children.Add(icon);

        _input = new TextBox { Style = (Style)Application.Current.Resources["S.Input"], FontSize = 17, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-2, 0, 0, 0) };
        _phA = MakePhrase(); _phB = MakePhrase();
        _phCurrent = _phA;
        _placeholderHost = new Grid { IsHitTestVisible = false, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Stretch };
        _placeholderHost.Children.Add(_phA);
        _placeholderHost.Children.Add(_phB);
        Grid.SetColumn(_placeholderHost, 1);
        Grid.SetColumn(_input, 1);
        bar.Children.Add(_placeholderHost);
        bar.Children.Add(_input);
        root.Children.Add(bar);

        _sep = Kit.Hairline(new Thickness(0));
        _sep.Visibility = Visibility.Collapsed;
        root.Children.Add(_sep);
        _list = new StackPanel { Margin = new Thickness(8, 6, 8, 8) };
        root.Children.Add(_list);
        Card.Child = root;

        _input.TextChanged += (_, _) => { UpdatePlaceholder(); UpdateSuggestions(); };
        _input.PreviewKeyDown += OnKey;

        _rotate = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3200) };
        _rotate.Tick += (_, _) => RotatePhrase();
        Loc.I.LanguageChanged += () => { _phraseIndex = 0; _phCurrent.Text = Loc.I.Phrases[0]; };
    }

    private static TextBlock MakePhrase() => new()
    {
        FontSize = 17, Foreground = Kit.B("B.Text3"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
        RenderTransform = new TranslateTransform(), FontFamily = (FontFamily)Application.Current.Resources["F.UI"],
    };

    public void Prepare()
    {
        _input.Text = "";
        _phraseIndex = 0;
        _phA.Text = Loc.I.Phrases[0];
        // Motion.Set clears running/held animations; plain assignment would be overridden by the last rotation.
        Motion.Set(_phA, OpacityProperty, 1); Motion.Set(_phA.RenderTransform, TranslateTransform.YProperty, 0); _phA.Effect = null;
        Motion.Set(_phB, OpacityProperty, 0); Motion.Set(_phB.RenderTransform, TranslateTransform.YProperty, 0); _phB.Effect = null;
        _phCurrent = _phA;
        UpdateSuggestions();
    }

    protected override void OnOpening()
    {
        _rotate.Start();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { _input.Focus(); Keyboard.Focus(_input); });
        Sounds.Play(Sounds.Cue.Open);
    }

    protected override void OnHiding()
    {
        _rotate.Stop();
    }

    private void UpdatePlaceholder()
    {
        var show = _input.Text.Length == 0;
        Motion.To(_placeholderHost, OpacityProperty, show ? 1 : 0, show ? 160 : 70);
    }

    private static readonly IEasingFunction Breath = new SineEase { EasingMode = EasingMode.EaseInOut };

    /// <summary>
    /// Focus-pull crossfade: the current phrase melts into blur while the next one resolves out of the same blur,
    /// in place, on one shared curve and duration (a 3px drift only hints direction). Nothing snaps or overshoots.
    /// </summary>
    private void RotatePhrase()
    {
        if (_input.Text.Length > 0) return;
        var phrases = Loc.I.Phrases;
        _phraseIndex = (_phraseIndex + 1) % phrases.Count;
        var outgoing = _phCurrent;
        var incoming = outgoing == _phA ? _phB : _phA;
        incoming.Text = phrases[_phraseIndex];
        const int dur = 640;
        const double blur = 9;

        Focus(outgoing, 0, blur, dur);
        Motion.To(outgoing, OpacityProperty, 0, dur, Breath);
        Motion.To(outgoing.RenderTransform, TranslateTransform.YProperty, -3, dur, Breath);

        Motion.Set(incoming, OpacityProperty, 0);
        Motion.Set(incoming.RenderTransform, TranslateTransform.YProperty, 3);
        Focus(incoming, blur, 0, dur);
        Motion.To(incoming, OpacityProperty, 1, dur, Breath);
        Motion.To(incoming.RenderTransform, TranslateTransform.YProperty, 0, dur, Breath);
        _phCurrent = incoming;
    }

    private static void Focus(TextBlock t, double from, double to, int ms)
    {
        var fx = new BlurEffect { Radius = from, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        t.Effect = fx;
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Breath };
        if (to == 0) a.Completed += (_, _) => { if (t.Effect == fx) t.Effect = null; };
        fx.BeginAnimation(BlurEffect.RadiusProperty, a);
    }

    private void UpdateSuggestions()
    {
        _list.Children.Clear();
        _rows.Clear();
        _sel = -1;
        var items = _history().Suggest(_input.Text).ToList();
        _sep.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        int i = 0;
        foreach (var h in items)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = Icons.Make(Icons.Clock, 16, Kit.B("B.Text3"));
            ic.Margin = new Thickness(4, 0, 12, 0);
            g.Children.Add(ic);
            var title = Kit.Text(string.IsNullOrWhiteSpace(h.Title) ? h.Host : h.Title, 13.5);
            Grid.SetColumn(title, 1);
            g.Children.Add(title);
            var host = Kit.Text(h.Host, 12, "B.Text3");
            host.Margin = new Thickness(12, 0, 4, 0);
            Grid.SetColumn(host, 2);
            g.Children.Add(host);
            var url = h.Url;
            var row = Kit.Row(g, () => Submit(url, raw: false), new Thickness(8, 8, 8, 8));
            // Staggered settle-in for freshly shown suggestions.
            row.Opacity = 0;
            row.RenderTransform = new TranslateTransform(0, 4);
            var delay = i * 18;
            Kit.Once(TimeSpan.FromMilliseconds(delay), () =>
            {
                Motion.To(row, OpacityProperty, 1, 160);
                Motion.To(row.RenderTransform, TranslateTransform.YProperty, 0, 260, Motion.Spring);
            });
            _rows.Add((row, url));
            _list.Children.Add(row);
            i++;
        }
    }

    private void Select(int idx)
    {
        _sel = idx;
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].row.BorderBrush = null;
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].row.Background = i == idx ? Kit.B("B.Selected") : new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _rows.Count > 0:
                Select((_sel + 1) % _rows.Count); e.Handled = true; break;
            case Key.Up when _rows.Count > 0:
                Select(_sel <= 0 ? _rows.Count - 1 : _sel - 1); e.Handled = true; break;
            case Key.Enter:
                e.Handled = true;
                if (_sel >= 0) Submit(_rows[_sel].url, raw: false);
                else if (_input.Text.Trim().Length > 0) Submit(_input.Text, raw: true);
                break;
        }
    }

    private void Submit(string text, bool raw)
    {
        var url = raw ? UrlHelper.Resolve(text) : text;
        if (string.IsNullOrEmpty(url)) return;
        Submitted?.Invoke(url);
    }
}
