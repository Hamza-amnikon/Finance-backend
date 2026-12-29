using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using RoleService.API.Authentication;
using RoleService.API.DTOs;
using RoleService.API.Models;
using RoleService.API.Services;

namespace RoleService.API.Controllers
{
    [ApiController]
    [Route("api/role")]
    public class RoleController : ControllerBase
    {
        private readonly IRoleService _service;

        public RoleController(IRoleService service)
        {
            _service = service;
        }

        [HttpGet("csrf")]
        [Authorize(AuthenticationSchemes = FinanceAuthenticationSchemes.BrowserSession)]
        public IActionResult GetCsrf([FromServices] IAntiforgery antiforgery)
        {
            Response.Headers.CacheControl = "no-store";

            return Ok(new
            {
                token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken
            });
        }

        [HttpGet]
        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        public async Task<ActionResult<List<Roles>>> GetRoles(
            CancellationToken cancellationToken)
        {
            var roles = await _service.GetAllAsync(cancellationToken);

            return Ok(roles);
        }

        [HttpGet("statuses")]
        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        public IActionResult GetStatuses()
        {
            return Ok(new
            {
                statuses = new[] { RoleStatus.Active, RoleStatus.Inactive },
                defaultStatus = RoleStatus.Active
            });
        }

        [HttpGet("active")]
        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        public async Task<ActionResult<List<Roles>>> GetActiveRoles(
            CancellationToken cancellationToken)
        {
            var roles = await _service.GetActiveAsync(cancellationToken);

            return Ok(roles);
        }

        [HttpGet("{id:int}")]
        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        public async Task<ActionResult<Roles>> GetRole(
            int id,
            CancellationToken cancellationToken)
        {
            var role = await _service.GetByIdAsync(id, cancellationToken);

            if (role is null)
            {
                return NotFound();
            }

            return Ok(role);
        }

        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        [HttpPost]
        public async Task<ActionResult<Roles>> CreateRole(
            RoleRequest request,
            CancellationToken cancellationToken)
        {
            var (result, role) = await _service.CreateAsync(
                request,
                cancellationToken);

            if (result == RoleChangeResult.DuplicateName)
            {
                return Conflict(new
                {
                    message = "A role with this name already exists."
                });
            }

            if (role is null)
            {
                throw new InvalidOperationException("The service did not return a created role.");
            }

            return CreatedAtAction(nameof(GetRole), new
            {
                id = role.RoleId
            }, role);
        }

        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateRole(
            int id,
            RoleRequest request,
            CancellationToken cancellationToken)
        {
            if (request.RoleId.HasValue && request.RoleId.Value != id)
            {
                return BadRequest(new
                {
                    message = "The role ID must match the URL."
                });
            }

            if (request.RowVersion is not { Length: 8 })
            {
                return BadRequest(new
                {
                    message = "Include the role's current row version."
                });
            }

            var result = await _service.UpdateAsync(
                id,
                request,
                request.RowVersion,
                cancellationToken);

            return GetChangeResponse(result);
        }

        [Authorize]
        [ServiceFilter(typeof(RoleManagementPermissionFilter))]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteRole(
            int id,
            CancellationToken cancellationToken)
        {
            var result = await _service.DeleteAsync(id, cancellationToken);

            return GetChangeResponse(result);
        }

        private IActionResult GetChangeResponse(RoleChangeResult result)
        {
            return result switch
            {
                RoleChangeResult.Success => NoContent(),
                RoleChangeResult.NotFound => NotFound(),
                RoleChangeResult.DuplicateName =>
                    Conflict(new
                    {
                        message = "A role with this name already exists."
                    }),
                RoleChangeResult.ConcurrencyConflict =>
                    Conflict(new
                    {
                        message = "The role changed. Reload it and try again."
                    }),
                RoleChangeResult.RoleInUse =>
                    Conflict(new
                    {
                        message =
                            "This role is in use and cannot be deleted. " +
                            "Reassign users to another role before deleting it."
                    }),
                _ => throw new InvalidOperationException("Unexpected role change result.")
            };
        }
    }
}
