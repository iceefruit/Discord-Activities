using Presence.Core;

namespace Presence.UI;

public sealed class AppRuleViewModel : ObservableObject
{
    private readonly Action _onToggled;
    private bool _isActiveRule;

    public AppRuleViewModel(AppRule rule, Action onToggled)
    {
        Rule = rule;
        _onToggled = onToggled;
    }

    public AppRule Rule { get; }
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public AppCategory Category => Rule.Category;
    public string CategoryLabel => Rule.Category == AppCategory.Cli ? "CLI" : Rule.Category.ToString();
    public string MatchSummary => BuildMatchSummary(Rule);

    public bool Enabled
    {
        get => Rule.Enabled;
        set
        {
            if (Rule.Enabled == value)
            {
                return;
            }

            Rule.Enabled = value;
            OnPropertyChanged();
            _onToggled();
        }
    }

    public bool IsActiveRule
    {
        get => _isActiveRule;
        set => SetProperty(ref _isActiveRule, value);
    }

    private static string BuildMatchSummary(AppRule rule)
    {
        if (rule.Category == AppCategory.Cli && rule.CommandKeywords.Count > 0)
        {
            return $"cli: {string.Join(", ", rule.CommandKeywords)}";
        }

        if (rule.ProcessNames.Count > 0)
        {
            return string.Join(", ", rule.ProcessNames);
        }

        return rule.Category.ToString().ToLowerInvariant();
    }
}
