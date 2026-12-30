using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    internal FeedbackClient FeedbackApi { get; init; } = new();
    CancellationTokenSource? feedbackSend;
    FeedbackResult? feedbackStatus;
    Task<PublicIssue[]>? catalog;
    bool imageLoading;
    Point maskStart;

    void FeedbackModeClick(object sender, RoutedEventArgs e) => ShowFeedbackMode(sender == PrivateMode);

    void ShowFeedbackMode(bool personal)
    {
        if (!personal) ResetLogPreview();
        ShowChoice(personal ? "PrivateMode" : "PublicFeedback", PrivateMode, PublicMode);
        PrivateForm.Visibility = personal ? Visibility.Visible : Visibility.Collapsed;
        PublicForm.Visibility = personal ? Visibility.Collapsed : Visibility.Visible;
        PageScroll.ScrollToHome();
    }

    void MoreDetailsClick(object sender, RoutedEventArgs e)
    {
        bool expand = PrivateOptions.Visibility != Visibility.Visible;
        PrivateOptions.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        DetailsArrow.Text = expand ? "⌄" : "›";
    }

    async void MessageChanged(object sender, TextChangedEventArgs e)
    {
        if (FeedbackMessage.Text.Trim().EnumerateRunes().Count() is < 10 or > 4000)
        {
            SimilarIssues.Visibility = Visibility.Collapsed;
            IssueMatches.Children.Clear();
            return;
        }
        if (catalog == null)
        {
            var request = catalog = Task.Run(() => FeedbackApi.GetIssues(CancellationToken.None));
            try { await request; }
            catch (Exception ex) { RecordError(ErrorArea.Feedback, ex); return; }
            if (closed || catalog != request || FeedbackMessage.Text.Trim().EnumerateRunes().Count() is < 10 or > 4000) return;
        }
        RefreshIssueMatches();
    }

    void RefreshIssueMatches()
    {
        if (catalog?.IsCompletedSuccessfully != true) return;
        IssueMatches.Children.Clear();
        foreach (var issue in FeedbackClient.Similar(catalog.Result, FeedbackMessage.Text, Display.Language.Code))
        {
            var state = T(issue.State == "open" ? "IssueOpen" : "IssueClosed");
            IssueLink($"#{issue.Number} · {state} · {issue.Title}", $"{IssuesUrl}/{issue.Number}");
            if (issue.State == "closed" && Version.TryParse(issue.FixedIn, out var version) &&
                version is { Build: >= 0, Revision: -1 } && version.ToString() == issue.FixedIn)
                IssueLink(T("FixedIn", version), NotesFor(version));
        }
        SimilarIssues.Visibility = IssueMatches.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void IssueLink(string text, string url)
    {
        var link = new Button
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            ToolTip = url, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 4, 0, 4)
        };
        link.SetResourceReference(ForegroundProperty, "Focus");
        link.Click += (_, _) => RunShell(new(url) { UseShellExecute = true });
        IssueMatches.Children.Add(link);
    }

    async void AddImageClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "PNG, JPEG|*.png;*.jpg;*.jpeg", Title = T("AddImage") };
        if (picker.ShowDialog(this) == true) await LoadImage(picker.FileName);
    }

    internal async Task LoadImage(string path)
    {
        if (imageLoading || feedbackSend != null || Preview.Source != null) return;
        imageLoading = true;
        AddImage.IsEnabled = SendFeedback.IsEnabled = false;
        ShowFeedbackStatus(new("ImageLoading"));
        try
        {
            var image = await Task.Run(() => FeedbackImage.Load(path));
            if (closed) return;
            Preview.Source = new WriteableBitmap(image);
            ImageEditor.Visibility = RemoveImage.Visibility = Visibility.Visible;
            AddImage.Visibility = Visibility.Collapsed;
            ShowFeedbackStatus();
            RemoveImage.Focus();
            ImageEditor.BringIntoView();
        }
        catch (Exception ex)
        {
            RecordError(ErrorArea.Image, ex);
            ShowFeedbackStatus(new("ImageError"));
        }
        finally
        {
            imageLoading = false;
            AddImage.IsEnabled = SendFeedback.IsEnabled = true;
        }
    }

    void RemoveImageClick(object sender, RoutedEventArgs e)
    {
        ClearImage();
        AddImage.Focus();
    }

    void ClearImage()
    {
        MaskCanvas.ReleaseMouseCapture();
        Preview.Source = null;
        ImageEditor.Visibility = RemoveImage.Visibility = Visibility.Collapsed;
        AddImage.Visibility = Visibility.Visible;
    }

    void StartMask(object sender, MouseButtonEventArgs e)
    {
        maskStart = e.GetPosition(MaskCanvas);
        if (!MaskCanvas.CaptureMouse()) return;
        DrawMask(sender, e);
        Mask.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    void DrawMask(object sender, MouseEventArgs e)
    {
        if (!MaskCanvas.IsMouseCaptured) return;
        var rect = new Rect(maskStart, e.GetPosition(MaskCanvas));
        Canvas.SetLeft(Mask, rect.X);
        Canvas.SetTop(Mask, rect.Y);
        Mask.Width = rect.Width;
        Mask.Height = rect.Height;
    }

    void EndMask(object sender, MouseButtonEventArgs e)
    {
        if (!MaskCanvas.IsMouseCaptured) return;
        Redact(new Rect(maskStart, e.GetPosition(MaskCanvas)));
        MaskCanvas.ReleaseMouseCapture();
        e.Handled = true;
    }

    internal void Redact(Rect area) => FeedbackImage.Blackout((WriteableBitmap)Preview.Source, area, MaskCanvas.RenderSize);

    void CancelMask(object sender, MouseEventArgs e) => Mask.Visibility = Visibility.Collapsed;

    void ShowFeedbackStatus(FeedbackResult? status = null)
    {
        feedbackStatus = status;
        RenderFeedbackStatus();
        if (status != null) FeedbackStatus.BringIntoView();
    }

    void RenderFeedbackStatus()
    {
        FeedbackStatus.Text = feedbackStatus is { } result
            ? T(result.Status, result.Reference ?? result.RetrySeconds.ToString(Display.Culture))
            : "";
        FeedbackStatus.Visibility = feedbackStatus == null ? Visibility.Collapsed : Visibility.Visible;
    }

    async void SendFeedbackClick(object sender, RoutedEventArgs e)
    {
        if (feedbackSend != null || imageLoading || !SendFeedback.IsVisible || MaskCanvas.IsMouseCaptured) return;
        var message = FeedbackMessage.Text.Trim();
        var email = FeedbackEmail.Text.Trim();
        if (message.EnumerateRunes().Count() is < 10 or > 4000 ||
            message.Any(c => c < 32 && c is not ('\n' or '\r' or '\t') || c == 127))
        {
            ShowFeedbackStatus(new("FeedbackLength"));
            return;
        }
        if (!FeedbackClient.ValidEmail(email))
        {
            ShowFeedbackStatus(new("FeedbackBadEmail"));
            return;
        }
        var kind = (string)PrivateKinds.Children.Cast<RadioButton>().First(b => b.IsChecked == true).Tag;
        var lang = Display.Language.Code;
        var details = ChosenDetails(PrivateOptions);
        if (AttachLog.IsVisible && AttachLog.IsChecked == true)
            details = details.Length == 0 ? LogPreview.Text : details + "\n" + LogPreview.Text;
        var image = Preview.Source as WriteableBitmap;
        image?.Freeze();
        using var request = feedbackSend = new CancellationTokenSource();
        FeedbackModes.IsEnabled = FeedbackFields.IsEnabled = false;
        SendFeedback.Visibility = Visibility.Collapsed;
        CancelFeedback.Visibility = Visibility.Visible;
        ShowFeedbackStatus(new("FeedbackSending"));
        CancelFeedback.Focus();
        try
        {
            var result = await Task.Run(async () =>
            {
                var png = image == null ? null : FeedbackImage.Encode(image);
                request.Token.ThrowIfCancellationRequested();
                return await FeedbackApi.Send(new(Guid.Empty, lang, kind, message, email == "" ? null : email,
                    details == "" ? null : details, png), request.Token);
            });
            if (closed) return;
            if (result.Reference != null)
            {
                ClearDraft();
                FeedbackFields.Visibility = Visibility.Collapsed;
                NewFeedback.Visibility = Visibility.Visible;
                NewFeedback.Focus();
            }
            else if (result.Status is "FeedbackFailed" or "FeedbackUncertain") RecordError(ErrorArea.Feedback);
            ShowFeedbackStatus(result);
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) RecordError(ErrorArea.Feedback, ex);
            if (!closed) ShowFeedbackStatus(new(request.IsCancellationRequested ? "FeedbackCancelled" : "FeedbackUncertain"));
        }
        finally
        {
            feedbackSend = null;
            if (!closed)
            {
                if (Preview.Source != null) Preview.Source = new WriteableBitmap(image!);
                FeedbackModes.IsEnabled = FeedbackFields.IsEnabled = true;
                CancelFeedback.Visibility = Visibility.Collapsed;
                SendFeedback.Visibility = FeedbackFields.Visibility;
            }
        }
    }

    void CancelFeedbackClick(object sender, RoutedEventArgs e) => feedbackSend?.Cancel();

    void ClearDraft()
    {
        foreach (var field in new[] { FeedbackMessage, FeedbackEmail })
        {
            field.IsUndoEnabled = false;
            field.Clear();
            field.IsUndoEnabled = true;
        }
        ClearImage();
        ResetLogPreview();
        foreach (CheckBox option in PrivateOptions.Children) option.IsChecked = false;
        if (PrivateOptions.Visibility == Visibility.Visible) MoreDetailsClick(this, new());
    }

    void NewFeedbackClick(object sender, RoutedEventArgs e)
    {
        FeedbackFields.Visibility = SendFeedback.Visibility = Visibility.Visible;
        NewFeedback.Visibility = Visibility.Collapsed;
        ShowFeedbackStatus();
        FeedbackMessage.Focus();
    }
}
