using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TotalHomeAid.Api.Infrastructure;

public static class ValidationResponses
{
    /// <summary>
    /// Automatic 400 responses keyed by the JSON field names the client sent
    /// ("email", "address.city"), not the C# names ("Email") or JSON paths ("$.email").
    /// </summary>
    public static IActionResult Create(ActionContext context)
    {
        // When the body can't be parsed, MVC also reports the action parameter itself ("request")
        // as missing. The field-level error is the useful one, so drop the parameter entry.
        var bodyParameters = context.ActionDescriptor.Parameters
            .Where(p => p.BindingInfo?.BindingSource == BindingSource.Body)
            .Select(p => p.Name).ToHashSet();
        var entries = context.ModelState.Where(e => e.Value is { Errors.Count: > 0 }).ToList();
        if (entries.Any(e => !bodyParameters.Contains(e.Key)))
        {
            entries = entries.Where(e => !bodyParameters.Contains(e.Key)).ToList();
        }

        var errors = entries
            .GroupBy(e => ToJsonName(e.Key))
            .ToDictionary(g => g.Key, g => g.SelectMany(e => e.Value!.Errors)
                .Select(err => string.IsNullOrEmpty(err.ErrorMessage) ? "The value is invalid." : err.ErrorMessage)
                .Distinct().ToArray());

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var template = factory.CreateValidationProblemDetails(context.HttpContext, context.ModelState);
        var problem = new ValidationProblemDetails(errors)
        {
            Type = template.Type,
            Title = template.Title,
            Status = template.Status,
            Instance = context.HttpContext.Request.Path,
        };
        foreach (var (key, value) in template.Extensions) problem.Extensions[key] = value;

        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    private static string ToJsonName(string key)
    {
        if (key.StartsWith("$.", StringComparison.Ordinal)) key = key[2..];
        else if (key == "$") return "";
        return string.Join('.', key.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName));
    }
}
