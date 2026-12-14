using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Newtonsoft.Json.Serialization;

namespace Kifa.Web.Api;

public class SnakeCaseQueryStringValueProviderFactory : IValueProviderFactory {
    public Task CreateValueProviderAsync(ValueProviderFactoryContext context) {
        ArgumentNullException.ThrowIfNull(context);
        context.ValueProviders.Add(new SnakeCaseQueryStringValueProvider(BindingSource.Query,
            context.ActionContext.HttpContext.Request.Query, CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }
}

public class SnakeCaseQueryStringValueProvider(BindingSource bindingSource,
    IQueryCollection values, CultureInfo? culture)
    : QueryStringValueProvider(bindingSource, values, culture) {
    static readonly SnakeCaseNamingStrategy SnakeCase = new();

    // snake_case is the strict canonical wire format for query parameters, matching JSON payloads.
    public override bool ContainsPrefix(string prefix)
        => base.ContainsPrefix(ToSnakeCase(prefix));

    public override ValueProviderResult GetValue(string key)
        => base.GetValue(ToSnakeCase(key));

    public override IDictionary<string, string> GetKeysFromPrefix(string prefix)
        => base.GetKeysFromPrefix(ToSnakeCase(prefix));

    public static string ToSnakeCase(string key) {
        if (string.IsNullOrEmpty(key)) {
            return key;
        }

        var segments = key.Split('.');
        for (var i = 0; i < segments.Length; i++) {
            var segment = segments[i];
            var bracketIndex = segment.IndexOf('[');
            if (bracketIndex >= 0) {
                var name = segment[..bracketIndex];
                var suffix = segment[bracketIndex..];
                segments[i] = SnakeCase.GetPropertyName(name, false) + suffix;
            } else {
                segments[i] = SnakeCase.GetPropertyName(segment, false);
            }
        }

        return string.Join('.', segments);
    }
}
