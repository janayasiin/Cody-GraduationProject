using CodyPlus.BLL.Services.Stages;
using CodyPlus.DAL.DTOs.Stages;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodyPlus.PL.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/stages")]
public class StagesController : ControllerBase
{
    private readonly IStageService _stageService;

    public StagesController(IStageService stageService)
    {
        _stageService = stageService;
    }

    [HttpGet]
    [ProducesResponseType<List<StageResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var stages = await _stageService.GetAllAsync(cancellationToken);
        return Ok(stages);
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType<StageDetailsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(int id, CancellationToken cancellationToken)
    {
        var stage = await _stageService.GetByIdAsync(id, cancellationToken);
        if (stage is null)
        {
            return NotFound();
        }

        return Ok(stage);
    }
}
