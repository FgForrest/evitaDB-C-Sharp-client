using EvitaDB.Client.Converters.DataTypes;
using EvitaDB.Client.Converters.Models.Data;
using EvitaDB.Client.DataTypes;
using EvitaDB.Client.Exceptions;
using EvitaDB.Client.Models;
using EvitaDB.Client.Models.Data;
using EvitaDB.Client.Models.ExtraResults;
using EvitaDB.Client.Models.Schemas;
using EvitaDB.Client.Queries;
using EvitaDB.Client.Queries.Requires;
using EvitaDB.Client.Utils;
using AttributeHistogram = EvitaDB.Client.Models.ExtraResults.AttributeHistogram;
using FacetSummary = EvitaDB.Client.Queries.Requires.FacetSummary;
using ReferenceSummary = EvitaDB.Client.Queries.Requires.ReferenceSummary;
using PriceHistogram = EvitaDB.Client.Models.ExtraResults.PriceHistogram;
using QueryTelemetry = EvitaDB.Client.Models.ExtraResults.QueryTelemetry;

namespace EvitaDB.Client.Converters.Models;

public static class ResponseConverter
{
    public static IDataChunk<T> ConvertToDataChunk<T>(GrpcQueryResponse grpcResponse,
        Func<GrpcDataChunk, IList<T>> converter)
    {
        GrpcDataChunk grpcRecordPage = grpcResponse.RecordPage;
        if (grpcRecordPage.ChunkCase == GrpcDataChunk.ChunkOneofCase.PaginatedList)
        {
            GrpcPaginatedList grpcPaginatedList = grpcRecordPage.PaginatedList;
            return new PaginatedList<T>(
                grpcPaginatedList.PageNumber,
                grpcPaginatedList.PageSize,
                grpcRecordPage.TotalRecordCount,
                converter.Invoke(grpcRecordPage)
            );
        }

        if (grpcRecordPage.ChunkCase == GrpcDataChunk.ChunkOneofCase.StripList)
        {
            GrpcStripList grpcStripList = grpcRecordPage.StripList;
            return new StripList<T>(
                grpcStripList.Offset,
                grpcStripList.Limit,
                grpcRecordPage.TotalRecordCount,
                converter.Invoke(grpcRecordPage)
            );
        }

        throw new EvitaInternalError(
            "Only PaginatedList or StripList expected, but got none!"
        );
    }

    public static IEvitaResponseExtraResult[] ToExtraResults(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        GrpcExtraResults? extraResults)
    {
        Query query = evitaRequest.Query;
        if (extraResults is null)
            return Array.Empty<IEvitaResponseExtraResult>();
        List<IEvitaResponseExtraResult> extraResultList = new List<IEvitaResponseExtraResult>();
        GrpcQueryTelemetry grpcQueryTelemetry = extraResults.QueryTelemetry;
        if (grpcQueryTelemetry is not null)
        {
            extraResultList.Add(ToQueryTelemetry(grpcQueryTelemetry));
        }

        GrpcHistogram grpcPriceHistogram = extraResults.PriceHistogram;
        if (grpcPriceHistogram is not null)
        {
            extraResultList.Add(new PriceHistogram(ToHistogram(grpcPriceHistogram)));
        }

        if (extraResults.AttributeHistogram.Count > 0)
        {
            extraResultList.Add(
                new AttributeHistogram(
                    extraResults.AttributeHistogram.ToDictionary(x =>
                        x.Key, value => ToHistogram(value.Value))
                )
            );
        }

        if (extraResults.SelfHierarchy is not null || extraResults.Hierarchy.Count > 0)
        {
            List<IRootHierarchyConstraint> hierarchyConstraints =
                QueryUtils.FindRequires<IRootHierarchyConstraint>(query);
            extraResultList.Add(
                new Hierarchy(
                    extraResults.SelfHierarchy is not null
                        ? ToHierarchy(
                            entitySchemaFetcher,
                            evitaRequest,
                            hierarchyConstraints[0],
                            extraResults.SelfHierarchy
                        )
                        : null,
                    extraResults.Hierarchy.ToDictionary(
                        x => x.Key,
                        x => ToHierarchy(
                            entitySchemaFetcher,
                            evitaRequest,
                            hierarchyConstraints
                                .OfType<HierarchyOfReference>()
                                .First(it => it.ReferenceNames.Any(name => name == x.Key)),
                            x.Value)
                    )
                )
            );
        }

        // Two wire fields carry the summary, chosen by which requirement the query used: `referenceSummary`
        // answers with `referenceGroupStatistics` and becomes a ReferenceSummary extra result, the deprecated
        // `facetSummary` answers with `facetGroupStatistics` and becomes a FacetSummary - two distinct extra
        // results, exactly as the Java driver's ResponseConverter produces them (the canonical field wins).
        if (extraResults.ReferenceGroupStatistics.Count > 0)
        {
            ReferenceSummary? referenceSummaryDefaults = QueryUtils.FindRequire<ReferenceSummary>(query);
            EntityFetch? defaultReferenceEntityFetch = referenceSummaryDefaults?.FacetEntityRequirement;
            EntityGroupFetch? defaultReferenceGroupFetch = referenceSummaryDefaults?.GroupEntityRequirement;

            Dictionary<string, ReferenceSummaryOfReference> referenceSummaryRequestIndex =
                QueryUtils.FindRequires<ReferenceSummaryOfReference>(query)
                    .ToDictionary(x => x.ReferenceName, x => x);

            extraResultList.Add(new Client.Models.ExtraResults.ReferenceSummary(
                extraResults.ReferenceGroupStatistics.Select(it =>
                {
                    EntityFetch? entityFetch;
                    EntityGroupFetch? entityGroupFetch;
                    if (referenceSummaryRequestIndex.TryGetValue(it.ReferenceName,
                            out ReferenceSummaryOfReference? referenceSummaryOfReference))
                    {
                        entityFetch = referenceSummaryOfReference.FacetEntityRequirement
                                      ?? defaultReferenceEntityFetch;
                        entityGroupFetch = referenceSummaryOfReference.GroupEntityRequirement
                                           ?? defaultReferenceGroupFetch;
                    }
                    else
                    {
                        entityFetch = defaultReferenceEntityFetch;
                        entityGroupFetch = defaultReferenceGroupFetch;
                    }

                    return ToReferenceGroupStatistics(entitySchemaFetcher, evitaRequest, entityFetch, entityGroupFetch, it);
                }).ToList()
            ));
        }
#pragma warning disable CS0612 // the deprecated wire message is still produced for `facetSummary` queries
        else if (extraResults.FacetGroupStatistics.Count > 0)
        {
            FacetSummary? facetSummaryRequirementsDefaults = QueryUtils.FindRequire<FacetSummary>(query);
            EntityFetch? defaultEntityFetch = facetSummaryRequirementsDefaults?.FacetEntityRequirement;
            EntityGroupFetch? defaultEntityGroupFetch = facetSummaryRequirementsDefaults?.GroupEntityRequirement;

            Dictionary<string, FacetSummaryOfReference> facetSummaryRequestIndex =
                QueryUtils.FindRequires<FacetSummaryOfReference>(query)
                    .ToDictionary(x => x.ReferenceName, x => x);

            extraResultList.Add(new Client.Models.ExtraResults.FacetSummary(
                extraResults.FacetGroupStatistics.Select(it =>
                {
                    string referenceName = it.ReferenceName;
                    EntityFetch? entityFetch;
                    EntityGroupFetch? entityGroupFetch;
                    if (facetSummaryRequestIndex.TryGetValue(referenceName,
                            out FacetSummaryOfReference? facetSummaryOfReference))
                    {
                        entityFetch = facetSummaryOfReference.FacetEntityRequirement ?? defaultEntityFetch;
                        entityGroupFetch = facetSummaryOfReference.GroupEntityRequirement ?? defaultEntityGroupFetch;
                    }
                    else
                    {
                        entityFetch = defaultEntityFetch;
                        entityGroupFetch = defaultEntityGroupFetch;
                    }

                    return ToFacetGroupStatistics(entitySchemaFetcher, evitaRequest, entityFetch, entityGroupFetch, it);
                }).ToList()
            ));
        }
#pragma warning restore CS0612

        return extraResultList.ToArray();
    }

    /// <summary>
    /// Converts the `referenceSummary` form of the group statistics, including the per-group histograms
    /// (keyed by histogram index name; empty when the reference schema defines none).
    /// </summary>
    private static ReferenceGroupStatistics ToReferenceGroupStatistics(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        EntityFetch? entityFetch,
        EntityGroupFetch? entityGroupFetch,
        GrpcReferenceGroupStatistics grpcReferenceGroupStatistics
    )
    {
        return new ReferenceGroupStatistics(
            grpcReferenceGroupStatistics.ReferenceName,
            grpcReferenceGroupStatistics.GroupEntity is not null
                ? EntityConverter.ToEntity<ISealedEntity>(entitySchemaFetcher,
                    grpcReferenceGroupStatistics.GroupEntity,
                    evitaRequest.DeriveCopyWith(grpcReferenceGroupStatistics.GroupEntity.EntityType,
                        entityGroupFetch!))
                : grpcReferenceGroupStatistics.GroupEntityReference is not null
                    ? EntityConverter.ToEntityReference(grpcReferenceGroupStatistics.GroupEntityReference)
                    : null,
            grpcReferenceGroupStatistics.Count,
            grpcReferenceGroupStatistics.FacetStatistics
                .Select(x => ToFacetStatistics(entitySchemaFetcher, evitaRequest, entityFetch, x))
                .ToDictionary(x => x.FacetEntity.PrimaryKey!.Value, x => x),
            grpcReferenceGroupStatistics.HistogramStatistics.ToDictionary(x => x.Key, x => ToHistogram(x.Value))
        );
    }

    private static FacetGroupStatistics ToFacetGroupStatistics(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        EntityFetch? entityFetch,
        EntityGroupFetch? entityGroupFetch,
#pragma warning disable CS0612 // the deprecated wire message is still produced for `facetSummary` queries
        GrpcFacetGroupStatistics grpcFacetGroupStatistics
#pragma warning restore CS0612
    )
    {
        return new FacetGroupStatistics(
            grpcFacetGroupStatistics.ReferenceName,
            grpcFacetGroupStatistics.GroupEntity is not null
                ? EntityConverter.ToEntity<ISealedEntity>(entitySchemaFetcher, grpcFacetGroupStatistics.GroupEntity,
                    evitaRequest.DeriveCopyWith(grpcFacetGroupStatistics.GroupEntity.EntityType, entityGroupFetch!))
                : grpcFacetGroupStatistics.GroupEntityReference is not null
                    ? EntityConverter.ToEntityReference(grpcFacetGroupStatistics.GroupEntityReference)
                    : null,
            grpcFacetGroupStatistics.Count,
            grpcFacetGroupStatistics.FacetStatistics
                .Select(x => ToFacetStatistics(entitySchemaFetcher, evitaRequest, entityFetch, x))
                .ToDictionary(x => x.FacetEntity.PrimaryKey!.Value, x => x)
        );
    }

    private static FacetStatistics ToFacetStatistics(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        EntityFetch? entityFetch,
        GrpcFacetStatistics grpcFacetStatistics
    )
    {
        return new FacetStatistics(
            grpcFacetStatistics.FacetEntity is not null
                ? EntityConverter.ToEntity<ISealedEntity>(
                    entitySchemaFetcher,
                    grpcFacetStatistics.FacetEntity,
                    evitaRequest.DeriveCopyWith(grpcFacetStatistics.FacetEntity.EntityType, entityFetch!)
                )
                : EntityConverter.ToEntityReference(grpcFacetStatistics.FacetEntityReference),
            grpcFacetStatistics.Requested,
            grpcFacetStatistics.Count,
            grpcFacetStatistics is { Impact: not null, MatchCount: not null }
                ? new RequestImpact(
                    grpcFacetStatistics.Impact.Value,
                    grpcFacetStatistics.MatchCount.Value,
                    // Carried, not re-derived: the server computes it as "matches something, and either changes
                    // the result or matches something on its own within its group", which `MatchCount > 0` alone
                    // cannot express.
                    grpcFacetStatistics.HasSense
                )
                : null
        );
    }

    private static Dictionary<string, List<LevelInfo>> ToHierarchy(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        IRootHierarchyConstraint rootHierarchyConstraint,
        GrpcHierarchy grpcHierarchy
    )
    {
        return grpcHierarchy
            .Hierarchy
            .ToDictionary(x => x.Key, x =>
            {
                IConstraint? hierarchyConstraint = QueryUtils.FindConstraint<IConstraint>(
                    rootHierarchyConstraint,
                    cnt => cnt is IHierarchyRequireConstraint hrc && x.Key == hrc.OutputName
                );
                EntityFetch? entityFetch = QueryUtils.FindConstraint<EntityFetch>(hierarchyConstraint!);
                return x.Value.LevelInfos.Select(y => ToLevelInfo(entitySchemaFetcher, evitaRequest, entityFetch, y))
                    .ToList();
            });
    }

    private static LevelInfo ToLevelInfo(
        Func<GrpcSealedEntity, ISealedEntitySchema> entitySchemaFetcher,
        EvitaRequest evitaRequest,
        EntityFetch? entityFetch,
        GrpcLevelInfo grpcLevelInfo
    )
    {
        return new LevelInfo(
            grpcLevelInfo.Entity is not null
                ? EntityConverter.ToEntity<ISealedEntity>(
                    entitySchemaFetcher,
                    grpcLevelInfo.Entity,
                    evitaRequest.DeriveCopyWith(
                        grpcLevelInfo.Entity.EntityType,
                        entityFetch!
                    )
                )
                : EntityConverter.ToEntityReference(grpcLevelInfo.EntityReference),
            grpcLevelInfo.Requested,
            grpcLevelInfo.QueriedEntityCount,
            grpcLevelInfo.ChildrenCount,
            grpcLevelInfo.Items.Select(it => ToLevelInfo(entitySchemaFetcher, evitaRequest, entityFetch, it)).ToList()
        );
    }

    private static QueryTelemetry ToQueryTelemetry(GrpcQueryTelemetry grpcQueryTelemetry)
    {
        return new QueryTelemetry(
            EvitaEnumConverter.ToQueryPhase(grpcQueryTelemetry.Operation),
            grpcQueryTelemetry.Start,
            grpcQueryTelemetry.SpentTime,
            grpcQueryTelemetry.Steps.Select(ToQueryTelemetry).ToList(),
            grpcQueryTelemetry.Arguments.Select(x => x.ToString()).ToArray()
        );
    }

    private static IHistogram ToHistogram(GrpcHistogram grpcHistogram)
    {
        return new Histogram(
            grpcHistogram.Buckets
                .Where(x => x is not null)
                .Select(ToBucket)
                .ToArray(),
            EvitaDataTypesConverter.ToDecimal(grpcHistogram.Max)
        );
    }

    private static Bucket ToBucket(GrpcHistogram.Types.GrpcBucket grpcBucket)
    {
        return new Bucket(
            EvitaDataTypesConverter.ToDecimal(grpcBucket.Threshold),
            grpcBucket.Occurrences,
            grpcBucket.Requested,
            grpcBucket.RelativeFrequency is null
                ? 0m
                : EvitaDataTypesConverter.ToDecimal(grpcBucket.RelativeFrequency)
        );
    }
}
