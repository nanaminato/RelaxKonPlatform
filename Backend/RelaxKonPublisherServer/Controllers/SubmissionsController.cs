using Microsoft.AspNetCore.Mvc;
using RelaxKon_Publisher.Services;

namespace RelaxKon_Publisher.Controllers;

[ApiController]
[Route("api/publisher/submissions")]
public sealed class SubmissionsController(SubmissionService service) : ControllerBase
{
    [HttpGet]
    public IActionResult List() => User.IsInRole("developer") || User.Can("review")
        ? Ok(service.List(User.Identity!.Name!, User.Can("review"))) : StatusCode(403);

    [HttpPost]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> Submit(Proposal request, CancellationToken ct) =>
        User.IsInRole("developer") ? Ok(await service.Submit(User.Identity!.Name!, request, ct)) : StatusCode(403);

    [HttpPost("{key:guid}/decision")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Decide(Guid key, Decision decision, CancellationToken ct) =>
        User.Can("review") ? Ok(await service.Decide(key, User.Identity!.Name!, decision, ct)) : StatusCode(403);

    [HttpGet("{key:guid}/files/{index:int}")]
    public IActionResult Preview(Guid key, int index) =>
        User.Can("review") ? Ok(service.Preview(key, index)) : StatusCode(403);
}
