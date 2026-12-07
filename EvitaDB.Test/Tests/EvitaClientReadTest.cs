using EvitaDB.Client;
using EvitaDB.Client.Exceptions;
using EvitaDB.Client.Models;
using EvitaDB.Client.Models.Cdc;
using EvitaDB.Client.Models.Data;
using EvitaDB.Client.Models.Data.Structure;
using EvitaDB.Client.Models.ExtraResults;
using EvitaDB.Client.Models.Schemas;
using EvitaDB.Client.Queries.Requires;
using EvitaDB.Test.Utils;
using static EvitaDB.Client.Queries.IQueryConstraints;

namespace EvitaDB.Test.Tests;

public class EvitaClientReadTest : BaseTest<SetupFixture>
{
    public EvitaClientReadTest(ITestOutputHelper outputHelper, SetupFixture setupFixture)
        : base(outputHelper, setupFixture)
    {
    }

    [Fact]
    public void ShouldQueryCatalog()
    {
        ICatalogSchema catalogSchema = Client!.QueryCatalog(
            Data.TestCatalog,
            x => x.GetCatalogSchema()
        );
        Assert.NotNull(catalogSchema);
        Assert.Equal(Data.TestCatalog, catalogSchema.Name);
    }

    [Fact]
    public void ShouldQueryOneEntityReference()
    {
        EntityReference entityReference = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryOneEntityReference(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(1)
                    )
                )
            ) ?? throw new Exception("Entity reference not found!"));
        Assert.NotNull(entityReference);
        Assert.Equal(Entities.Product, entityReference.Type);
        Assert.Equal(1, entityReference.PrimaryKey);
    }

    [Fact]
    public void ShouldNotQueryOneMissingEntity()
    {
        EntityReference? entityReference = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryOneEntityReference(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(-100)
                    )
                )
            ));
        Assert.Null(entityReference);
    }

    [Fact]
    public void ShouldQueryOneSealedEntity()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        int primaryKey = products.ElementAt(Random.Next(products.Count)).PrimaryKey!.Value;
        ISealedEntity sealedEntity = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryOneSealedEntity(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(primaryKey)
                    ),
                    Require(
                        EntityFetch(
                            HierarchyContent(),
                            AttributeContentAll(),
                            AssociatedDataContentAll(),
                            PriceContentAll(),
                            ReferenceContentAllWithAttributes(),
                            DataInLocalesAll()
                        )
                    )
                )
            ) ?? throw new EvitaInvalidUsageException("Entity not found"));

        Assert.NotNull(sealedEntity);
        Assert.Equal(Entities.Product, sealedEntity.Type);
        Assert.False(products.Single(x => x.PrimaryKey == primaryKey).DiffersFrom(sealedEntity));
    }

    [Fact]
    public void ShouldQueryListOfEntityReferences()
    {
        int[] requestedIds = { 1, 2, 5 };
        IList<EntityReference> entityReferences = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryListOfEntityReferences(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(requestedIds)
                    )
                )
            ));

        Assert.NotNull(entityReferences);
        Assert.Equal(3, entityReferences.Count);

        for (int i = 0; i < entityReferences.Count; i++)
        {
            EntityReference entityReference = entityReferences.ElementAt(i);
            Assert.Equal(Entities.Product, entityReference.Type);
            Assert.Equal(requestedIds[i], entityReference.PrimaryKey);
        }
    }

    [Fact]
    public void ShouldQueryListOfSealedEntities()
    {
        int[] requestedIds = { 1, 2, 5 };
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        IList<ISealedEntity> sealedEntities = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryListOfSealedEntities(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(requestedIds)
                    ),
                    Require(
                        EntityFetchAll()
                    )
                )
            ));

        Assert.NotNull(sealedEntities);
        Assert.Equal(3, sealedEntities.Count);

        for (int i = 0; i < sealedEntities.Count; i++)
        {
            ISealedEntity sealedEntity = sealedEntities.ElementAt(i);
            Assert.Equal(Entities.Product, sealedEntity.Type);
            Assert.Equal(requestedIds[i], sealedEntity.PrimaryKey);
            Assert.Equal(products.Single(x => x.PrimaryKey == requestedIds[i]), sealedEntity);
        }
    }

    [Fact]
    public void ShouldGetListWithExtraResults()
    {
        ISealedEntity? someProductWithCategory = SetupFixture.CreatedEntities[Entities.Product]
            .Where(it => it.GetReferences(Data.ReferenceCategories).Any())
            .FirstOrDefault(it => it.GetAllPricesForSale().Count > 0);
        IList<IPrice> allPricesForSale = someProductWithCategory!.GetAllPricesForSale();
        EvitaResponse<ISealedEntity> result = Client!.QueryCatalog(
            Data.TestCatalog,
            session =>
            {
                return session.QuerySealedEntity(
                    Query(
                        Collection(Entities.Product),
                        FilterBy(
                            PriceInPriceLists(allPricesForSale.Select(x => x.PriceList)
                                .ToArray()),
                            PriceInCurrency(allPricesForSale.Select(x => x.Currency)
                                .First()),
                            EntityLocaleEquals(someProductWithCategory.GetAllLocales().First())
                        ),
                        Require(
                            EntityFetchAll(),
                            QueryTelemetry(),
                            PriceHistogram(20),
                            AttributeHistogram(20, Data.AttributeQuantity),
                            HierarchyOfReference(
                                Data.ReferenceCategories,
                                FromRoot(Data.HierarchyReferenceRoot, EntityFetchAll())
                            ),
                            FacetSummaryOfReference(Data.ReferenceRelatedProducts, FacetStatisticsDepth.Impact)
                        )
                    )
                );
            }
        );

        Assert.NotNull(result);
        Assert.True(result.RecordPage.TotalRecordCount > 0);

        Assert.NotNull(result.GetExtraResult<Client.Models.ExtraResults.QueryTelemetry>());

        Client.Models.ExtraResults.PriceHistogram? priceHistogram =
            result.GetExtraResult<Client.Models.ExtraResults.PriceHistogram>();
        Assert.NotNull(priceHistogram);
        Assert.True(priceHistogram.Max.CompareTo(priceHistogram.Min) >= 0);
        Assert.True(priceHistogram.Buckets.Length > 0);
        Assert.True(priceHistogram.Min.CompareTo(0m) > 0);

        Client.Models.ExtraResults.AttributeHistogram? attributeHistogram =
            result.GetExtraResult<Client.Models.ExtraResults.AttributeHistogram>();
        Assert.NotNull(attributeHistogram);
        IHistogram? theHistogram = attributeHistogram.GetHistogram(Data.AttributeQuantity);
        Assert.NotNull(theHistogram);
        Assert.True(theHistogram.Max.CompareTo(theHistogram.Min) >= 0);
        Assert.True(theHistogram.Buckets.Length > 0);
        Assert.True(theHistogram.Min.CompareTo(0m) > 0);

        Hierarchy? hierarchy = result.GetExtraResult<Hierarchy>();
        Assert.NotNull(hierarchy);
        IDictionary<string, List<LevelInfo>>? categoryHierarchy =
            hierarchy.GetReferenceHierarchy(Data.ReferenceCategories);
        Assert.NotNull(categoryHierarchy);
        Assert.True(categoryHierarchy[Data.HierarchyReferenceRoot].Count >= 0);

        Client.Models.ExtraResults.FacetSummary? facetSummary =
            result.GetExtraResult<Client.Models.ExtraResults.FacetSummary>();
        Assert.NotNull(facetSummary);
        Assert.True(facetSummary.GetFacetGroupStatistics().Count > 0);
    }

    [Fact]
    public void ShouldGetSingleEntity()
    {
        ISealedEntity? sealedEntity = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntity(
                Entities.Product,
                7,
                EntityFetchAll().Requirements!
            ));

        Assert.NotNull(sealedEntity);

        Assert.Equal(Entities.Product, sealedEntity.Type);
        Assert.Equal(7, sealedEntity.PrimaryKey);
        Assert.Equal(SetupFixture.CreatedEntities[Entities.Product].Single(x => x.PrimaryKey == 7), sealedEntity);
    }

    [Fact]
    public void ShouldEnrichSingleEntity()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        ISealedEntity? sealedEntity = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntity(
                Entities.Product,
                7,
                AttributeContent()
            )
        );

        Assert.Equal(Entities.Product, sealedEntity!.Type);
        Assert.Equal(7, sealedEntity.PrimaryKey);
        Assert.True(products.Single(x => x.PrimaryKey == 7).DiffersFrom(sealedEntity));

        ISealedEntity? enrichedEntity = Client.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntity(
                Entities.Product,
                7,
                EntityFetchAll().Requirements!
            )
        );

        Assert.Equal(Entities.Product, enrichedEntity!.Type);
        Assert.Equal(7, enrichedEntity.PrimaryKey);

        ISealedEntity entityToCompare = products.Single(x => x.PrimaryKey == 7);

        Assert.False(entityToCompare.DiffersFrom(enrichedEntity));
    }

    [Fact]
    public void ShouldLimitSingleEntity()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        ISealedEntity? sealedEntity = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntity(
                Entities.Product,
                7,
                EntityFetchAll().Requirements!
            ));

        Assert.Equal(Entities.Product, sealedEntity!.Type);
        Assert.Equal(7, sealedEntity.PrimaryKey);
        Assert.False(products.Single(x => x.PrimaryKey == 7).DiffersFrom(sealedEntity));

        ISealedEntity? limitedEntity = Client.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntity(
                Entities.Product,
                7,
                AttributeContent()
            ));

        Assert.Equal(Entities.Product, limitedEntity!.Type);
        Assert.Equal(7, limitedEntity.PrimaryKey);
        Assert.True(products.Single(x => x.PrimaryKey == 7).DiffersFrom(limitedEntity));
    }

    [Fact]
    public void ShouldEnrichPartiallyLoadedEntity()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        (ISealedEntity partial, ISealedEntity enriched) = Client!.QueryCatalog(
            Data.TestCatalog,
            session =>
            {
                ISealedEntity partiallyLoaded = session.GetEntity(Entities.Product, 7, AttributeContent())!;
                return (partiallyLoaded, session.EnrichEntity(partiallyLoaded, EntityFetchAll().Requirements!));
            }
        );

        Assert.True(products.Single(x => x.PrimaryKey == 7).DiffersFrom(partial));
        Assert.Equal(Entities.Product, enriched.Type);
        Assert.Equal(7, enriched.PrimaryKey);
        Assert.False(products.Single(x => x.PrimaryKey == 7).DiffersFrom(enriched));
    }

    [Fact]
    public async Task ShouldEnrichAndLimitEntityAsync()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        using EvitaClientSession session = Client!.CreateReadOnlySession(Data.TestCatalog);

        ISealedEntity partiallyLoaded = (await session.GetEntityAsync(Entities.Product, 7,
            [AttributeContent()], TestContext.Current.CancellationToken))!;
        ISealedEntity enriched = await session.EnrichEntityAsync(partiallyLoaded,
            EntityFetchAll().Requirements!, TestContext.Current.CancellationToken);
        Assert.False(products.Single(x => x.PrimaryKey == 7).DiffersFrom(enriched));

        ISealedEntity limited = await session.EnrichOrLimitEntityAsync(enriched,
            [AttributeContent()], TestContext.Current.CancellationToken);
        Assert.Equal(7, limited.PrimaryKey);
        Assert.True(products.Single(x => x.PrimaryKey == 7).DiffersFrom(limited));
        Assert.Empty(limited.GetPrices());
    }

    [Fact]
    public void ShouldLimitRichEntityViaEnrichOrLimit()
    {
        IList<ISealedEntity> products = SetupFixture.CreatedEntities[Entities.Product];
        ISealedEntity limited = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.EnrichOrLimitEntity(
                session.GetEntity(Entities.Product, 7, EntityFetchAll().Requirements!)!,
                AttributeContent()
            )
        );

        Assert.Equal(7, limited.PrimaryKey);
        Assert.True(products.Single(x => x.PrimaryKey == 7).DiffersFrom(limited));
        Assert.Empty(limited.GetPrices());
    }

    [Fact]
    public void ShouldFailToEnrichRemovedEntity()
    {
        EntityAlreadyRemovedException exception = Assert.Throws<EntityAlreadyRemovedException>(() =>
            Client!.QueryCatalog(
                Data.TestCatalog,
                session =>
                {
                    // an entity instance whose primary key the server does not know - as if it was removed
                    // since it was loaded
                    ISealedEntity missing = new InitialEntityBuilder(
                        session.GetEntitySchemaOrThrow(Entities.Product), 999_999
                    ).ToInstance();
                    return session.EnrichEntity(missing, AttributeContent());
                }
            )
        );
        Assert.Equal(Entities.Product, exception.EntityType);
        Assert.Equal(999_999, exception.EntityPrimaryKey);
    }

    [Fact]
    public void ShouldReturnReferenceSummaryForReferenceSummaryRequirement()
    {
        Client.Queries.Query query = Query(
            Collection(Entities.Product),
            Require(
                ReferenceSummaryOfReference(Data.ReferenceRelatedProducts, FacetStatisticsDepth.Impact)
            )
        );
        (EvitaResponse<ISealedEntity> first, EvitaResponse<ISealedEntity> second) = Client!.QueryCatalog(
            Data.TestCatalog,
            session => (session.QuerySealedEntity(query), session.QuerySealedEntity(query))
        );

        Client.Models.ExtraResults.ReferenceSummary? referenceSummary =
            first.GetExtraResult<Client.Models.ExtraResults.ReferenceSummary>();
        Assert.NotNull(referenceSummary);
        // the canonical requirement yields the canonical result type only - as in the Java driver
        Assert.IsNotType<Client.Models.ExtraResults.FacetSummary>(referenceSummary);
        Assert.Null(first.GetExtraResult<Client.Models.ExtraResults.FacetSummary>());
        Assert.NotEmpty(referenceSummary.GetReferenceStatistics());
        Assert.All(referenceSummary.GetReferenceStatistics(),
            group => Assert.Equal(Data.ReferenceRelatedProducts, group.ReferenceName));
        // every group is reachable through the lookup by its group key (or as the non-grouped statistics)
        Assert.All(referenceSummary.GetReferenceStatistics(), group => Assert.Same(group,
            group.GroupEntity is null
                ? referenceSummary.GetReferenceGroupStatistics(Data.ReferenceRelatedProducts)
                : referenceSummary.GetReferenceGroupStatistics(Data.ReferenceRelatedProducts,
                    group.GroupEntity.PrimaryKey!.Value)));

        // structural equality over the whole statistics tree
        Client.Models.ExtraResults.ReferenceSummary? sameSummary =
            second.GetExtraResult<Client.Models.ExtraResults.ReferenceSummary>();
        Assert.Equal(referenceSummary, sameSummary);
        Assert.Equal(referenceSummary.GetHashCode(), sameSummary!.GetHashCode());
    }

    [Fact]
    public void ShouldReturnFacetSummaryOnlyForDeprecatedFacetSummaryRequirement()
    {
        EvitaResponse<ISealedEntity> response = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QuerySealedEntity(
                Query(
                    Collection(Entities.Product),
                    Require(
                        FacetSummaryOfReference(Data.ReferenceRelatedProducts, FacetStatisticsDepth.Impact)
                    )
                )
            )
        );

        Client.Models.ExtraResults.FacetSummary? facetSummary =
            response.GetExtraResult<Client.Models.ExtraResults.FacetSummary>();
        Assert.NotNull(facetSummary);
        Assert.Null(response.GetExtraResult<Client.Models.ExtraResults.ReferenceSummary>());
        Assert.NotEmpty(facetSummary.GetFacetGroupStatistics());
        Assert.StartsWith("Facet summary with:", facetSummary.ToString());
    }

    [Fact]
    public void ShouldRetrieveCollectionSize()
    {
        int productCount = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.GetEntityCollectionSize(Entities.Product));

        Assert.Equal(SetupFixture.CreatedEntities[Entities.Product].Count, productCount);
    }

    [Fact]
    public void ShouldQueryListOfSealedEntitiesEvenWithoutProperRequirements()
    {
        IList<ISealedEntity> sealedEntities = Client!.QueryCatalog(
            Data.TestCatalog,
            session => session.QueryListOfSealedEntities(
                Query(
                    Collection(Entities.Product),
                    FilterBy(
                        EntityPrimaryKeyInSet(1, 2, 5)
                    )
                )
            ));
        Assert.Equal(3, sealedEntities.Count);
    }

    [Fact]
    public void ShouldListCatalogNames()
    {
        ISet<string> catalogNames = ListCatalogNames(Client!);
        OutputHelper.WriteLine(string.Join(", ", catalogNames));
        Assert.Single(catalogNames);
        Assert.Contains(Data.TestCatalog, catalogNames);
    }

    [Fact]
    public async Task ShouldBeAbleToRunParallelClients()
    {
        EvitaClient anotherParallelClient = await EvitaClient.Create(Client!.Configuration);
        _ = ListCatalogNames(anotherParallelClient);
        _ = ListCatalogNames(Client);
    }

    private static ISet<string> ListCatalogNames(EvitaClient client)
    {
        return client.GetCatalogNames();
    }

    [Fact]
    public void ShouldTestCdc()
    {
        EvitaClientSession evitaClientSession = Client!.CreateReadOnlySession(Data.TestCatalog);
        IEnumerable<ChangeCatalogCapture> captures = evitaClientSession.GetMutationsHistory(
                new ChangeCatalogCaptureRequest(
                    1,
                    5,
                    [
                        new ChangeCatalogCaptureCriteria.CdcCriteriaBuilder()
                            .WithArea(CaptureArea.Data)
                            .WithSite(new DataSite.Builder().WithEntityType(Entities.Product).Build())
                            .Build()
                    ],
                    CaptureContent.Body
                )
            );
        foreach (ChangeCatalogCapture capture in captures.Take(5))
        {
            OutputHelper.WriteLine(capture.Operation.ToString());
        }
    }
}
