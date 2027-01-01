using Microsoft.AspNetCore.Mvc;
using RelaxKonBuild;
using RelaxKon_Publisher.Models;
using RelaxKon_Publisher.Services;

namespace RelaxKon_Publisher.Controllers;

[ApiController]
[Route("api/publisher")]
public sealed class PublisherController(PublisherService publisher, ChannelService channels, PublisherAccess access) : ControllerBase
{
    [HttpGet("session")]
    public object Session() => new { name = User.Identity!.Name, role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)!.Value };

    [HttpGet("accounts")]
    public IActionResult Accounts() => User.IsInRole("admin") ?
        Ok(access.Accounts.Select(a => new { a.Name, a.Role, developer = access.IsDeveloper(a.Name) })) : StatusCode(403);

    [HttpPost("accounts")]
    public IActionResult SetRole(RoleChange request)
    {
        if (!User.IsInRole("admin")) return StatusCode(403);
        access.SetRole(request.Name, request.Role);
        return Accounts();
    }

    [HttpGet("channels")]
    public Task<object> Channels(CancellationToken ct) => channels.Inspect(ct);

    [HttpGet("tasks")]
    public object Tasks() => publisher.Recent();

    [HttpPost("channels")]
    public ActionResult<PublisherJob> Channel(ChannelRequest request)
    {
        var permission = request.Action switch { "sync" => "build", "review" or "approve" => "review", _ => "admin" };
        if (!User.Can(permission)) return StatusCode(403);
        return Accepted(channels.Start(request, User.Identity!.Name!));
    }

    [HttpGet("targets")]
    public Target[] Targets() => publisher.List();

    [HttpPost("generate")]
    public ActionResult<PublisherJob> Generate(BuildRequest request) => User.Can("build") ? Accepted(publisher.Start(request, User.Identity!.Name!)) : StatusCode(403);

    [HttpGet("jobs/{id:guid}")]
    public ActionResult<PublisherJob> Job(Guid id) => publisher.GetJob(id) is { } job ? Ok(job) : NotFound();

    [HttpPost("jobs/{id:guid}/cancel")]
    public ActionResult<PublisherJob> Cancel(Guid id) {
        var job = publisher.GetJob(id);
        if (job == null) return NotFound();
        if (!User.IsInRole("admin") && (job.Actor != User.Identity!.Name || !User.Can(job.Permission))) return StatusCode(403);
        return Ok(publisher.GetJob(id, true));
    }
}
