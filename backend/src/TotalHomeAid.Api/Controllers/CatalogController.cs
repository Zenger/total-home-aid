using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Controllers;

/// <summary>Reference data shared by the app and the server. No sign-in needed.</summary>
[ApiController]
[Route("catalog")]
public sealed class CatalogController(IOptions<TermsOptions> terms) : ControllerBase
{
    public static readonly string[] PaymentAcknowledgements = ["depositAcknowledged", "paymentTermsAcknowledged", "nonPaymentAcknowledged"];

    /// <summary>The 13 services with their measurement kind and questions.</summary>
    [HttpGet("services")]
    [ResponseCache(Duration = 3600)]
    public ActionResult<IReadOnlyList<ServiceDefinition>> Services() => Ok(ServiceCatalog.All);

    [HttpGet("terms")]
    public ActionResult<TermsResponse> Terms() => new TermsResponse(terms.Value.CurrentVersion, PaymentAcknowledgements);
}
