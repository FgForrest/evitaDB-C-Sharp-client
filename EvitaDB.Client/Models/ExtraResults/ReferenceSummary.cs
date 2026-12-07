using System.Collections.Immutable;
using EvitaDB.Client.DataTypes;
using EvitaDB.Client.Exceptions;
using EvitaDB.Client.Models.Data;
using EvitaDB.Client.Models.Data.Structure;
using EvitaDB.Client.Models.Data.Structure.Predicates;
using EvitaDB.Client.Models.Schemas;
using EvitaDB.Client.Models.Schemas.Dtos;
using EvitaDB.Client.Utils;

namespace EvitaDB.Client.Models.ExtraResults;

/// <summary>
/// Statistics of the references of the queried entities - the extra result of the <c>referenceSummary</c> /
/// <c>referenceSummaryOfReference</c> requirements. For each reference it carries the statistics of every group
/// (and of the facets in it), plus the per-group histograms when the reference schema defines histogram indexes.
/// </summary>
/// <remarks>
/// Mirrors Java's <c>io.evitadb.api.requestResponse.extraResult.ReferenceSummary</c>. The deprecated
/// <c>facetSummary</c> requirements produce the <see cref="FacetSummary"/> subclass instead; the two are distinct
/// extra results, so <c>GetExtraResult&lt;ReferenceSummary&gt;()</c> answers a <c>referenceSummary</c> query and
/// <c>GetExtraResult&lt;FacetSummary&gt;()</c> a <c>facetSummary</c> one - exactly as in the Java driver.
/// </remarks>
public class ReferenceSummary : IEvitaResponseExtraResult, IPrettyPrintable
{
    private readonly IReadOnlyDictionary<string, ReferenceStatistics> _referenceStatistics;

    public ReferenceSummary(IDictionary<string, ICollection<ReferenceGroupStatistics>> referenceStatistics)
    {
        Dictionary<string, ReferenceStatistics> result = new(referenceStatistics.Count);
        foreach (KeyValuePair<string, ICollection<ReferenceGroupStatistics>> entry in referenceStatistics)
        {
            result.Add(entry.Key, ReferenceStatistics.Of(entry.Key, entry.Value));
        }

        _referenceStatistics = result;
    }

    public ReferenceSummary(ICollection<ReferenceGroupStatistics> referenceStatistics)
    {
        Dictionary<string, ReferenceStatistics> result = new();
        foreach (IGrouping<string, ReferenceGroupStatistics> group in referenceStatistics.GroupBy(x => x.ReferenceName))
        {
            result.Add(group.Key, ReferenceStatistics.Of(group.Key, group.ToList()));
        }

        _referenceStatistics = result;
    }

    /// <summary>
    /// Returns the statistics of the non-grouped references of the passed reference name, or null.
    /// </summary>
    public ReferenceGroupStatistics? GetReferenceGroupStatistics(string referencedEntityType) =>
        _referenceStatistics.TryGetValue(referencedEntityType, out ReferenceStatistics? stats)
            ? stats.NonGroupedStatistics
            : null;

    /// <summary>
    /// Returns the statistics of the group with the passed primary key of the passed reference name, or null.
    /// </summary>
    public ReferenceGroupStatistics? GetReferenceGroupStatistics(string referencedEntityType, int groupId) =>
        _referenceStatistics.TryGetValue(referencedEntityType, out ReferenceStatistics? stats)
            ? stats.GetReferenceGroupStatistics(groupId)
            : null;

    /// <summary>
    /// Returns statistics of all groups of all references - for each reference the non-grouped statistics come
    /// first, followed by the grouped ones (the order of the Java counterpart).
    /// </summary>
    public ICollection<ReferenceGroupStatistics> GetReferenceStatistics() =>
        _referenceStatistics.Values.SelectMany(x => x.All()).ToList();

    public override int GetHashCode()
    {
        // order-independent, like Java's `Map.hashCode` (a sum of the entry hashes)
        int result = 0;
        foreach (KeyValuePair<string, ReferenceStatistics> entry in _referenceStatistics)
        {
            result += entry.Key.GetHashCode() ^ entry.Value.GetHashCode();
        }

        return result;
    }

    public override bool Equals(object? o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o == null || GetType() != o.GetType()) return false;
        ReferenceSummary that = (ReferenceSummary)o;

        if (_referenceStatistics.Count != that._referenceStatistics.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, ReferenceStatistics> referenceEntry in _referenceStatistics)
        {
            if (!that._referenceStatistics.TryGetValue(referenceEntry.Key, out ReferenceStatistics? thatStatistics) ||
                !referenceEntry.Value.Equals(thatStatistics))
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString()
    {
        return "Reference summary with: " + _referenceStatistics.Count + " references";
    }

    public string PrettyPrint()
    {
        PrettyPrintingContext context = new PrettyPrintingContext();
        return PrettyPrint(
            statistics =>
                statistics.GroupEntity is ISealedEntity entity
                    ? PrintRepresentative(entity, context)
                    : "",
            facetStatistics => facetStatistics.FacetEntity is ISealedEntity entity
                ? PrintRepresentative(entity, context)
                : ""
        );
    }

    private static string PrintRepresentative(ISealedEntity entity, PrettyPrintingContext context)
    {
        AttributeValuePredicate attributePredicate = ((Entity)entity).AttributePredicate;
        if (!attributePredicate.WasFetched())
        {
            return "";
        }

        ISet<string> set = attributePredicate.AttributeSet;
        if (!set.Any())
        {
            return string.Join(", ", context.GetRepresentativeAttribute(entity.Schema)
                .Select(attribute => EvitaDataTypes.FormatValue(entity.GetAttribute(attribute)?.ToString())));
        }

        if (set.Count == 1)
        {
            return EvitaDataTypes.FormatValue(entity.GetAttribute(set.First()));
        }

        ISet<string> representativeAttributes = context.GetRepresentativeAttribute(entity.Schema);
        return string.Join(", ", set
            .Where(x => representativeAttributes.Contains(x))
            .Select(attribute => EvitaDataTypes.FormatValue(entity.GetAttribute(attribute)?.ToString())));
    }

    /// <summary>
    /// Pretty prints the summary using the passed renderers for groups and facets. The header stays
    /// `Facet summary:` for both result types - Java prints it the same way and the documentation fixtures
    /// depend on it.
    /// </summary>
    public string PrettyPrint(Func<ReferenceGroupStatistics, string> groupRenderer,
        Func<FacetStatistics, string> facetRenderer)
    {
        return "Facet summary:\n" + string.Join("\n", _referenceStatistics
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .SelectMany(groupsByReferenceName => groupsByReferenceName.Value.All()
                .Select(statistics => "\t" + groupsByReferenceName.Key + ": " +
                                      (groupRenderer(statistics).Trim() != ""
                                          ? groupRenderer(statistics)
                                          : statistics.GroupEntity?.PrimaryKey.ToString() ?? "non-grouped") +
                                      " [" + statistics.Count + "]:\n" +
                                      string.Join("\n", statistics
                                          .GetFacetStatistics()
                                          .Select(facet => "\t\t[" +
                                                           (facet.Requested
                                                               ? "X"
                                                               : facet.Impact is null or { HasSense: true }
                                                                   ? " "
                                                                   : "-") + "] " +
                                                           (facetRenderer(facet).Trim() != ""
                                                               ? facetRenderer(facet)
                                                               : facet.FacetEntity.PrimaryKey.ToString()) +
                                                           " (" + facet.Count + ")" +
                                                           (facet.Impact != null ? " " + facet.Impact : "")
                                          )
                                      )
                )
            )
        );
    }

    /// <summary>
    /// Statistics of a single reference - the non-grouped statistics and the statistics of each group, keyed by
    /// the group primary key in the order the server returned them.
    /// </summary>
    private sealed class ReferenceStatistics
    {
        public ReferenceGroupStatistics? NonGroupedStatistics { get; }
        private readonly Dictionary<int, ReferenceGroupStatistics> _groupedStatistics;

        private ReferenceStatistics(ReferenceGroupStatistics? nonGroupedStatistics,
            Dictionary<int, ReferenceGroupStatistics> groupedStatistics)
        {
            NonGroupedStatistics = nonGroupedStatistics;
            _groupedStatistics = groupedStatistics;
        }

        public static ReferenceStatistics Of(string referenceName, IEnumerable<ReferenceGroupStatistics> statistics)
        {
            ReferenceGroupStatistics? nonGrouped = null;
            Dictionary<int, ReferenceGroupStatistics> grouped = new();
            foreach (ReferenceGroupStatistics groupStatistics in statistics)
            {
                if (groupStatistics.GroupEntity is null)
                {
                    nonGrouped ??= groupStatistics;
                }
                else
                {
                    int groupId = groupStatistics.GroupEntity.PrimaryKey!.Value;
                    if (!grouped.TryAdd(groupId, groupStatistics))
                    {
                        throw new EvitaInternalError(
                            $"There is already group for reference `{referenceName}` with id `{groupId}`.");
                    }
                }
            }

            return new ReferenceStatistics(nonGrouped, grouped);
        }

        public ReferenceGroupStatistics? GetReferenceGroupStatistics(int groupId) =>
            _groupedStatistics.TryGetValue(groupId, out ReferenceGroupStatistics? groupStatistics)
                ? groupStatistics
                : null;

        public IEnumerable<ReferenceGroupStatistics> All()
        {
            if (NonGroupedStatistics is not null)
            {
                yield return NonGroupedStatistics;
            }

            foreach (ReferenceGroupStatistics groupStatistics in _groupedStatistics.Values)
            {
                yield return groupStatistics;
            }
        }

        public override bool Equals(object? o)
        {
            if (ReferenceEquals(this, o)) return true;
            if (o is not ReferenceStatistics that) return false;
            return Equals(NonGroupedStatistics, that.NonGroupedStatistics) &&
                   EqualityUtils.SequenceEqualInOrder(_groupedStatistics, that._groupedStatistics);
        }

        public override int GetHashCode()
        {
            int result = NonGroupedStatistics?.GetHashCode() ?? 0;
            return 31 * result + EqualityUtils.OrderIndependentHash(_groupedStatistics);
        }
    }

    private sealed class PrettyPrintingContext
    {
        /// <summary>
        /// Contains set of representative attribute names for each entity type.
        /// </summary>
        private Dictionary<string, ISet<string>> RepresentativeAttributes { get; } = new();

        /// <summary>
        /// Returns set of <see cref="EntityAttributeSchema.Representative"/> names for passed entity schema.
        /// </summary>
        /// <param name="entitySchema">Entity schema to get representative attributes for.</param>
        /// <returns>Set of representative attribute names.</returns>
        public ISet<string> GetRepresentativeAttribute(IEntitySchema entitySchema)
        {
            if (RepresentativeAttributes.TryGetValue(entitySchema.Name, out ISet<string>? attributes))
            {
                return attributes;
            }

            ISet<string> attributeNames = entitySchema
                .Attributes
                .Values
                .Where(x => x.Representative)
                .Select(a => a.Name)
                .ToHashSet();
            RepresentativeAttributes.Add(entitySchema.Name, attributeNames);
            return attributeNames;
        }
    }
}

/// <summary>
/// Statistics of a single group of a single reference - how many queried entities have a reference in the group,
/// the statistics of every facet in it, and the histograms computed for the group (keyed by the histogram index
/// name of the reference schema; empty unless the schema defines histogram indexes).
/// </summary>
public class ReferenceGroupStatistics
{
    public string ReferenceName { get; }
    public IEntityClassifier? GroupEntity { get; }
    public int Count { get; }

    private readonly Dictionary<int, FacetStatistics> _facetStatistics;
    private readonly IReadOnlyDictionary<string, IHistogram> _histogramStatistics;

    public ReferenceGroupStatistics(string referenceName, IEntityClassifier? groupEntity, int count,
        Dictionary<int, FacetStatistics> facetStatistics,
        IReadOnlyDictionary<string, IHistogram>? histogramStatistics = null)
    {
        ReferenceName = referenceName;
        GroupEntity = groupEntity;
        Count = count;
        _facetStatistics = facetStatistics;
        _histogramStatistics = histogramStatistics ?? ImmutableDictionary<string, IHistogram>.Empty;
    }

    public ReferenceGroupStatistics(ReferenceSchema referenceSchema, IEntityClassifier? groupEntity, int count,
        Dictionary<int, FacetStatistics> facetStatistics,
        IReadOnlyDictionary<string, IHistogram>? histogramStatistics = null)
        : this(referenceSchema.Name, VerifyGroupType(referenceSchema, groupEntity), count, facetStatistics,
            histogramStatistics)
    {
    }

    public ReferenceGroupStatistics(ReferenceSchema referenceSchema, IEntityClassifier? groupEntity, int count,
        ICollection<FacetStatistics> facetStatistics,
        IReadOnlyDictionary<string, IHistogram>? histogramStatistics = null)
        : this(referenceSchema.Name, VerifyGroupType(referenceSchema, groupEntity), count,
            ToFacetStatisticsIndex(facetStatistics), histogramStatistics)
    {
    }

    public FacetStatistics? GetFacetStatistics(int facetId) =>
        _facetStatistics.TryGetValue(facetId, out FacetStatistics? facetStatistics) ? facetStatistics : null;

    public ICollection<FacetStatistics> GetFacetStatistics() =>
        _facetStatistics.Values.ToImmutableList();

    /// <summary>
    /// Returns the histogram computed for the passed histogram index name, or null.
    /// </summary>
    public IHistogram? GetHistogramStatistics(string histogramIndexName) =>
        _histogramStatistics.TryGetValue(histogramIndexName, out IHistogram? histogram) ? histogram : null;

    /// <summary>
    /// Returns all histograms computed for this group, keyed by histogram index name.
    /// </summary>
    public IReadOnlyDictionary<string, IHistogram> GetHistogramStatistics() => _histogramStatistics;

    private static IEntityClassifier? VerifyGroupType(ReferenceSchema referenceSchema, IEntityClassifier? groupEntity)
    {
        if (groupEntity != null)
        {
            string schemaGroupType = referenceSchema.ReferencedGroupType ?? referenceSchema.ReferencedEntityType;
            Assert.IsPremiseValid(groupEntity.Type.Equals(schemaGroupType),
                $"Group entity is from different collection (`{groupEntity.Type}`) than the group or entity (`{schemaGroupType}`).");
        }

        return groupEntity;
    }

    private static Dictionary<int, FacetStatistics> ToFacetStatisticsIndex(ICollection<FacetStatistics> facetStatistics)
    {
        Dictionary<int, FacetStatistics> result = new(facetStatistics.Count);
        foreach (FacetStatistics statistics in facetStatistics)
        {
            if (!result.TryAdd(statistics.FacetEntity.PrimaryKey!.Value, statistics))
            {
                throw new EvitaInternalError("Statistics are expected to be unique!");
            }
        }

        return result;
    }

    public override bool Equals(object? o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o == null || GetType() != o.GetType()) return false;
        ReferenceGroupStatistics that = (ReferenceGroupStatistics)o;
        return ReferenceName.Equals(that.ReferenceName) &&
               Count == that.Count &&
               Equals(GroupEntity, that.GroupEntity) &&
               EqualityUtils.SequenceEqualInOrder(_facetStatistics, that._facetStatistics) &&
               HistogramsEqual(_histogramStatistics, that._histogramStatistics);
    }

    public override int GetHashCode()
    {
        int result = ReferenceName.GetHashCode();
        result = 31 * result + (GroupEntity?.PrimaryKey ?? 0);
        result = 31 * result + Count;
        result = 31 * result + EqualityUtils.OrderIndependentHash(_facetStatistics);
        result = 31 * result + _histogramStatistics.Count;
        return result;
    }

    /// <summary>
    /// <see cref="Histogram"/> has no structural equality of its own, so histograms are compared by their bounds,
    /// count and buckets (<see cref="Bucket"/> is a record, so the buckets compare by value).
    /// </summary>
    private static bool HistogramsEqual(IReadOnlyDictionary<string, IHistogram> histograms,
        IReadOnlyDictionary<string, IHistogram> thatHistograms)
    {
        if (histograms.Count != thatHistograms.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, IHistogram> entry in histograms)
        {
            if (!thatHistograms.TryGetValue(entry.Key, out IHistogram? thatHistogram) ||
                entry.Value.Min != thatHistogram.Min ||
                entry.Value.Max != thatHistogram.Max ||
                entry.Value.OverallCount != thatHistogram.OverallCount ||
                !entry.Value.Buckets.SequenceEqual(thatHistogram.Buckets))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// What adding one facet to the filter would do to the current result.
/// </summary>
/// <remarks>
/// <para>
/// Every figure here is measured against the query <em>as it stands</em>, the contents of its
/// <c>userFilter</c> included — so a price band or another group's selection is reflected in
/// <see cref="MatchCount"/>, and <see cref="Difference"/> is the change from the count the client is currently
/// showing. That is what separates these from <see cref="FacetStatistics.Count"/>, which is computed with the
/// whole <c>userFilter</c> stripped and therefore stays still while the customer works.
/// </para>
/// <para>
/// <see cref="Difference"/> is positive when adding the facet <em>widens</em> the result, which happens for
/// another option in a group that already has one: evitaDB ORs facets within a group and ANDs between groups.
/// </para>
/// </remarks>
/// <param name="Difference">
/// How many entities would be added to, or removed from, the current result.
/// </param>
/// <param name="MatchCount">How many would match if the facet were added.</param>
/// <param name="HasSense">
/// Whether offering the facet leads anywhere: false when adding it would match nothing, and also when it would
/// change nothing and matches nothing on its own within its group.
/// <b>The server's answer, not a local guess.</b> This was <c>MatchCount &gt; 0</c> for a long time while the
/// wire carried <c>hasSense</c> — see <c>documentation/upgrading-evitadb.md#known-porting-pitfalls</c>.
/// </param>
public record RequestImpact(int Difference, int MatchCount, bool HasSense)
{
    public override string ToString()
    {
        return Difference switch
        {
            > 0 => $"+{Difference}",
            < 0 => $"{Difference}",
            _ => "0"
        };
    }
}

public class FacetStatistics : IComparable<FacetStatistics>
{
    public IEntityClassifier FacetEntity { get; }
    public bool Requested { get; }
    public int Count { get; }
    public RequestImpact? Impact { get; }

    public FacetStatistics(IEntityClassifier facetEntity, bool requested, int count, RequestImpact? impact)
    {
        FacetEntity = facetEntity;
        Requested = requested;
        Count = count;
        Impact = impact;
    }

    public int CompareTo(FacetStatistics? other)
    {
        if (FacetEntity.PrimaryKey is null && other?.FacetEntity.PrimaryKey is not null)
        {
            return -1;
        }

        if (FacetEntity.PrimaryKey is not null && other?.FacetEntity.PrimaryKey is null)
        {
            return 1;
        }

        if (FacetEntity.PrimaryKey is null && other?.FacetEntity.PrimaryKey is null)
        {
            return 0;
        }

        return (int)FacetEntity.PrimaryKey?.CompareTo(other?.FacetEntity.PrimaryKey)!;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(FacetEntity, Requested, Count, Impact);
    }

    public override bool Equals(object? o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o == null || GetType() != o.GetType()) return false;
        FacetStatistics that = (FacetStatistics)o;
        return Requested == that.Requested && Count == that.Count && Equals(FacetEntity, that.FacetEntity) &&
               Equals(Impact, that.Impact);
    }

    public override string ToString()
    {
        return $"FacetStatistics[facetEntity={FacetEntity}, requested={Requested}, count={Count}, impact={Impact}]";
    }
}

/// <summary>
/// Map comparison helpers mirroring the Java `equals`/`hashCode` contracts the statistics are ported from.
/// </summary>
internal static class EqualityUtils
{
    /// <summary>
    /// Compares two maps entry by entry in iteration order - the Java counterparts iterate both
    /// `LinkedHashMap`s side by side, so the same order is part of equality there too.
    /// </summary>
    public static bool SequenceEqualInOrder<TValue>(Dictionary<int, TValue> map, Dictionary<int, TValue> thatMap)
    {
        if (map.Count != thatMap.Count)
        {
            return false;
        }

        using Dictionary<int, TValue>.Enumerator it = map.GetEnumerator();
        using Dictionary<int, TValue>.Enumerator thatIt = thatMap.GetEnumerator();
        while (it.MoveNext() && thatIt.MoveNext())
        {
            if (it.Current.Key != thatIt.Current.Key || !Equals(it.Current.Value, thatIt.Current.Value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Order-independent hash of a map, like Java's `Map.hashCode` (sum of key ^ value hashes).
    /// </summary>
    public static int OrderIndependentHash<TValue>(Dictionary<int, TValue> map)
    {
        int result = 0;
        foreach (KeyValuePair<int, TValue> entry in map)
        {
            result += entry.Key ^ (entry.Value?.GetHashCode() ?? 0);
        }

        return result;
    }
}
