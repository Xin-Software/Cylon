using Microsoft.AspNetCore.Components.Routing;

namespace Cylon.Frontend.Layout;

public sealed class WorkItemsNavLink : NavLink
{
    protected override bool ShouldMatch(string currentUri) =>
        new Uri(currentUri).AbsolutePath == "/" || base.ShouldMatch(currentUri);
}
