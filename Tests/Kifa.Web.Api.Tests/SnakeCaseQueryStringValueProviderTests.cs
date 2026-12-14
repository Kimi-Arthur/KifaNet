using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FluentAssertions;
using Kifa.Service;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kifa.Web.Api.Tests;

public class SnakeCaseQueryStringValueProviderTests {
    [Theory]
    [InlineData("LinkedFields", "linked_fields")]
    [InlineData("LinkedFields[0]", "linked_fields[0]")]
    [InlineData("options.LinkedFields", "options.linked_fields")]
    [InlineData("ClearRefreshMetadata", "clear_refresh_metadata")]
    [InlineData("FieldsToMerge", "fields_to_merge")]
    [InlineData("Refresh", "refresh")]
    [InlineData("", "")]
    public void ToSnakeCaseConvertsExpectedKeysTest(string input, string expected) {
        SnakeCaseQueryStringValueProvider.ToSnakeCase(input).Should().Be(expected);
    }

    [Fact]
    public void LookupUsesStrictSnakeCaseTest() {
        var snakeOnlyCtx = new DefaultHttpContext {
            Request = {
                QueryString = new QueryString(
                    "?linked_fields=lexeme&linked_fields=other&clear_refresh_metadata=true&fields_to_merge=a")
            }
        };
        var snakeProvider = new SnakeCaseQueryStringValueProvider(BindingSource.Query,
            snakeOnlyCtx.Request.Query, CultureInfo.InvariantCulture);

        snakeProvider.ContainsPrefix("LinkedFields").Should().BeTrue();
        snakeProvider.GetValue("LinkedFields").Values.ToArray().Should().Equal("lexeme", "other");
        snakeProvider.ContainsPrefix("ClearRefreshMetadata").Should().BeTrue();
        snakeProvider.GetValue("ClearRefreshMetadata").FirstValue.Should().Be("true");
        snakeProvider.ContainsPrefix("FieldsToMerge").Should().BeTrue();
        snakeProvider.GetValue("FieldsToMerge").FirstValue.Should().Be("a");

        // Legacy PascalCase query keys do not match in strict snake_case mode.
        var pascalOnlyCtx = new DefaultHttpContext {
            Request = {
                QueryString = new QueryString("?LinkedFields=lexeme")
            }
        };
        var pascalProvider = new SnakeCaseQueryStringValueProvider(BindingSource.Query,
            pascalOnlyCtx.Request.Query, CultureInfo.InvariantCulture);
        pascalProvider.ContainsPrefix("LinkedFields").Should().BeFalse();
        Assert.Equal(ValueProviderResult.None, pascalProvider.GetValue("LinkedFields"));

        // Top-level camelCase action parameter names resolve from snake_case, not camelCase.
        var actionSnakeCtx = new DefaultHttpContext {
            Request = {
                QueryString = new QueryString("?season_id=2&episode_id=5&day_offset=-1")
            }
        };
        var actionSnakeProvider = new SnakeCaseQueryStringValueProvider(BindingSource.Query,
            actionSnakeCtx.Request.Query, CultureInfo.InvariantCulture);
        actionSnakeProvider.GetValue("seasonId").FirstValue.Should().Be("2");
        actionSnakeProvider.GetValue("episodeId").FirstValue.Should().Be("5");
        actionSnakeProvider.GetValue("dayOffset").FirstValue.Should().Be("-1");

        var actionCamelCtx = new DefaultHttpContext {
            Request = {
                QueryString = new QueryString("?seasonId=2")
            }
        };
        var actionCamelProvider = new SnakeCaseQueryStringValueProvider(BindingSource.Query,
            actionCamelCtx.Request.Query, CultureInfo.InvariantCulture);
        actionCamelProvider.ContainsPrefix("seasonId").Should().BeFalse();
        Assert.Equal(ValueProviderResult.None, actionCamelProvider.GetValue("seasonId"));
    }

    [Fact]
    public async Task MvcModelBindingUsesStrictSnakeCaseQueryParamsTest() {
        var services = new ServiceCollection();
        services.AddLogging();
        new Startup(new ConfigurationBuilder().Build()).ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var mvcOptions = provider.GetRequiredService<IOptions<MvcOptions>>().Value;
        mvcOptions.ValueProviderFactories.Should()
            .ContainSingle(f => f is SnakeCaseQueryStringValueProviderFactory);
        mvcOptions.ValueProviderFactories.Should()
            .NotContain(f => f.GetType() == typeof(QueryStringValueProviderFactory));

        var binderFactory = provider.GetRequiredService<IModelBinderFactory>();
        var metadataProvider = provider.GetRequiredService<IModelMetadataProvider>();

        var snakeOptions = await BindQueryAsync<KifaDataOptions>(binderFactory, metadataProvider,
            mvcOptions, "?refresh=true&fields=Id&linked_fields=lexeme&linked_fields=other");
        snakeOptions.Refresh.Should().BeTrue();
        snakeOptions.Fields.Should().Equal("Id");
        snakeOptions.LinkedFields.Should().Equal("lexeme", "other");

        var pascalOptions = await BindQueryAsync<KifaDataOptions>(binderFactory, metadataProvider,
            mvcOptions, "?LinkedFields=lexeme");
        pascalOptions.LinkedFields.Should().BeEmpty();

        var fixOptions = await BindQueryAsync<FixOptions>(binderFactory, metadataProvider,
            mvcOptions, "?clear_refresh_metadata=true&fields_to_merge=foo&fields_to_merge=bar");
        fixOptions.ClearRefreshMetadata.Should().BeTrue();
        fixOptions.FieldsToMerge.Should().BeEquivalentTo(["foo", "bar"]);
    }

    static async Task<T> BindQueryAsync<T>(IModelBinderFactory binderFactory,
        IModelMetadataProvider metadataProvider, MvcOptions mvcOptions, string queryString)
        where T : class, new() {
        var httpContext = new DefaultHttpContext {
            Request = {
                QueryString = new QueryString(queryString)
            }
        };
        var actionContext =
            new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        var factoryContext = new ValueProviderFactoryContext(actionContext);
        foreach (var factory in mvcOptions.ValueProviderFactories) {
            await factory.CreateValueProviderAsync(factoryContext);
        }

        var metadata = metadataProvider.GetMetadataForType(typeof(T));
        var binder = binderFactory.CreateBinder(new ModelBinderFactoryContext {
            Metadata = metadata,
            BindingInfo = new BindingInfo {
                BindingSource = BindingSource.Query
            },
            CacheToken = metadata
        });

        var bindingContext = DefaultModelBindingContext.CreateBindingContext(actionContext,
            new CompositeValueProvider(factoryContext.ValueProviders), metadata, new BindingInfo {
                BindingSource = BindingSource.Query
            }, "");
        await binder.BindModelAsync(bindingContext);
        bindingContext.Result.IsModelSet.Should().BeTrue();
        return bindingContext.Result.Model.Should().BeOfType<T>().Subject;
    }
}
