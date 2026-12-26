using AkashicRecords.App.Views;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App;

// The question card of Organisation › Transitions on the desktop (PalierCard). Looked at when the app starts and at each new
// day, never in between: a sync or a click elsewhere cannot make a new one appear.
public partial class MainWindow
{
    private readonly TransitionStepRepository _palierRepository = new(new SqliteConnectionFactory());
    private PalierCard? _palierCard;
    private TransitionStep? _palier; // the level on the card

    private void ShowPalierCardIfDue()
    {
        if (AppPaths.InSlot || _screenshotMode) return; // nothing from a profile slot on the desktop
        HidePalierCard(); // yesterday's, left unanswered
        if (!_config.IsEnabled("Organisation", "Transitions")) return;
        var transitions = _transitionRepository.GetAll().ToDictionary(t => t.Id);
        var step = Paliers.ToAsk(transitions.Keys.Select(_palierRepository.GetByTransition), DateTime.Now, out var alreadyShown);
        if (step is null) return;
        if (!alreadyShown)
        {
            Paliers.MarkAsked(step, DateTime.Now);
            _palierRepository.SaveAsk(step);
        }
        _palier = step;
        if (_palierCard is null)
        {
            _palierCard = new PalierCard(_config);
            _palierCard.Answered += OnPalierAnswered;
            _palierCard.OfferAnswered += OnPalierOfferAnswered;
            _palierCard.Dismissed += OnPalierDismissed;
        }
        _palierCard.ShowQuestion(transitions[step.TransitionId].Title, step.Text);
        _palierCard.Show();
    }

    private void HidePalierCard()
    {
        _palier = null;
        _palierCard?.Hide();
    }

    // The row as it is now: it may have changed since the card was shown (the page, the phone).
    private TransitionStep? FreshPalier() =>
        _palier is { } shown ? _palierRepository.GetByTransition(shown.TransitionId).FirstOrDefault(s => s.Id == shown.Id) : null;

    private void OnPalierAnswered(int effort)
    {
        if (FreshPalier() is not { IsDone: false } step || _transitionRepository.GetById(step.TransitionId) is not { } transition) { HidePalierCard(); return; }
        Paliers.Answer(step, effort, DateTime.Now);
        _palierRepository.SaveAsk(step);
        _palierRepository.ClearMisses();
        switch (Paliers.Offer(step, DateTime.Now))
        {
            // The offer follows in the same card: it is not a second question on another day.
            case PalierOffer.Next:
                var next = _palierRepository.GetByTransition(step.TransitionId).SkipWhile(s => s.Id != step.Id).Skip(1).FirstOrDefault(s => !s.IsDone);
                _palierCard?.ShowOffer(transition.Title, step.Text, next is null ? "Il est tenu ?" : $"On passe à « {next.Text} » ?", "Oui", "Pas encore");
                break;
            case PalierOffer.Split:
                _palierCard?.ShowOffer(transition.Title, step.Text, "Deux mois d'effort. Le couper en plus petit ?", "Voir la transition", "Le garder comme ça");
                break;
            default:
                HidePalierCard();
                break;
        }
        RefreshOrganisationPage();
    }

    private void OnPalierOfferAnswered(bool yes)
    {
        if (FreshPalier() is not { IsDone: false } step) { HidePalierCard(); return; }
        var split = Paliers.Offer(step, DateTime.Now) == PalierOffer.Split;
        HidePalierCard();
        if (yes && split)
        {
            // Cutting it is typing a name: on the transition's page, which makes the same offer.
            OpenPalierPage(step.TransitionId);
            return;
        }
        if (yes)
        {
            _palierRepository.SetDone(step.Id, true);
        }
        else
        {
            Paliers.Decline(step, DateTime.Now);
            _palierRepository.SaveAsk(step);
        }
        RefreshOrganisationPage();
    }

    private void OnPalierDismissed()
    {
        // Closed is still « not answered »: it only stops waiting today.
        if (FreshPalier() is { AskOpen: true } step)
        {
            step.AskOpen = false;
            _palierRepository.SaveAsk(step);
        }
        _palier = null;
    }

    /// <summary>A level was answered or moved on the page, or by a sync: the card goes when it has nothing left to ask.</summary>
    public void OnPaliersChanged()
    {
        if (_palier is null || _palierCard is not { IsVisible: true }) return;
        if (FreshPalier() is not { IsDone: false, IsFact: false } step || (!step.AskOpen && Paliers.Offer(step, DateTime.Now) == PalierOffer.None)) HidePalierCard();
    }

    private void OpenPalierPage(int transitionId)
    {
        if (!IsVisible) ToggleVisibility();
        Activate();
        NavigateToSearchResult(new SearchResult(SearchResultKind.Transition, "Organisation", string.Empty, string.Empty, transitionId, null, null));
    }

    private void RefreshOrganisationPage()
    {
        if (SectionContent.Content is OrganisationView view) view.RefreshPaliers();
    }
}
