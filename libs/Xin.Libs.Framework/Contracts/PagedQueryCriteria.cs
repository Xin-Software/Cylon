namespace Xin.Libs.Framework.Contracts;

public abstract record PagedQueryCriteria<TSortBy>
    where TSortBy : Enum
{
    public virtual TSortBy SortBy { get; init; } =
        (TSortBy)Enum.GetValues(typeof(TSortBy)).GetValue(0)!;
    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;
    public int? Skip { get; init; }
    public int? Take { get; init; }
}
