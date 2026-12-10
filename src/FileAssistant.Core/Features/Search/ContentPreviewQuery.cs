namespace FileAssistant.Core.Features.Search;

public sealed record ContentPreviewQuery(IReadOnlyList<string> Terms, int LimitMB)
{
    public static ContentPreviewQuery? FromRequest(SearchRequest? request)
    {
        if (request?.ContentLimitMB is not { } limit || limit < 0 || string.IsNullOrWhiteSpace(request.Text)) return null;
        if (!request.SearchContent && !SearchRules.MayContainContentFilter(request.Text)) return null;
        var terms = SearchRules.Compile(request).Groups.SelectMany(group => group)
            .Select(term => term.Condition)
            .Where(condition => !condition.Negated && condition.Field is SearchField.Content or SearchField.NameOrContent)
            .Select(condition => (string)condition.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return terms.Length == 0 ? null : new(terms, limit);
    }
}
