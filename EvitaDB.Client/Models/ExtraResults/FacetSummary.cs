using EvitaDB.Client.Models.Data;
using EvitaDB.Client.Models.Schemas.Dtos;

namespace EvitaDB.Client.Models.ExtraResults;

/// <summary>
/// Extra result of the deprecated <c>facetSummary</c> / <c>facetSummaryOfReference</c> requirements - the same
/// statistics as <see cref="ReferenceSummary"/>, which it extends, in the older shape.
/// </summary>
/// <remarks>
/// Mirrors Java's <c>FacetSummary extends ReferenceSummary</c> (deprecated since 2026.2, kept for backward
/// compatibility until evitaDB#538). A query using <c>referenceSummary</c> yields a <see cref="ReferenceSummary"/>
/// instead, so it is read with <c>GetExtraResult&lt;ReferenceSummary&gt;()</c>.
/// </remarks>
public class FacetSummary : ReferenceSummary
{
    public FacetSummary(IDictionary<string, ICollection<FacetGroupStatistics>> referenceStatistics)
        : base(referenceStatistics.ToDictionary(
            x => x.Key,
            ICollection<ReferenceGroupStatistics> (x) => x.Value.Cast<ReferenceGroupStatistics>().ToList()))
    {
    }

    public FacetSummary(ICollection<FacetGroupStatistics> referenceStatistics)
        : base(referenceStatistics.Cast<ReferenceGroupStatistics>().ToList())
    {
    }

    public FacetGroupStatistics? GetFacetGroupStatistics(string referencedEntityType) =>
        GetReferenceGroupStatistics(referencedEntityType) as FacetGroupStatistics;

    public FacetGroupStatistics? GetFacetGroupStatistics(string referencedEntityType, int groupId) =>
        GetReferenceGroupStatistics(referencedEntityType, groupId) as FacetGroupStatistics;

    /// <summary>
    /// Returns statistics of all groups of all references (Java's <c>getReferenceStatistics()</c>, typed to the
    /// facet form).
    /// </summary>
    public ICollection<FacetGroupStatistics> GetFacetGroupStatistics() =>
        GetReferenceStatistics().OfType<FacetGroupStatistics>().ToList();

    public string PrettyPrint(Func<FacetGroupStatistics, string> groupRenderer,
        Func<FacetStatistics, string> facetRenderer)
    {
        return PrettyPrint(statistics => groupRenderer((FacetGroupStatistics)statistics), facetRenderer);
    }

    public override bool Equals(object? o) => base.Equals(o);

    public override int GetHashCode() => base.GetHashCode();

    public override string ToString()
    {
        return base.ToString().Replace("Reference summary", "Facet summary");
    }
}

/// <summary>
/// Group statistics of the deprecated <c>facetSummary</c> result - see <see cref="ReferenceGroupStatistics"/>.
/// </summary>
public class FacetGroupStatistics : ReferenceGroupStatistics
{
    public FacetGroupStatistics(string referenceName, IEntityClassifier? groupEntity, int count,
        Dictionary<int, FacetStatistics> facetStatistics)
        : base(referenceName, groupEntity, count, facetStatistics)
    {
    }

    public FacetGroupStatistics(ReferenceSchema referenceSchema, IEntityClassifier? groupEntity, int count,
        Dictionary<int, FacetStatistics> facetStatistics)
        : base(referenceSchema, groupEntity, count, facetStatistics)
    {
    }

    public FacetGroupStatistics(ReferenceSchema referenceSchema, IEntityClassifier? groupEntity, int count,
        ICollection<FacetStatistics> facetStatistics)
        : base(referenceSchema, groupEntity, count, facetStatistics)
    {
    }
}
