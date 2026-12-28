using Jellyfin.Api.Controllers;
using Jellyfin.Api.Extensions;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DeleteMergeVersions;

public sealed class DeleteMergedMovieFilter(
    ILibraryManager libraryManager,
    IUserManager userManager,
    ILogger<DeleteMergedMovieFilter> logger) : IAsyncActionFilter
{
    private readonly SemaphoreSlim _deletes = new(1);

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!HttpMethods.IsDelete(context.HttpContext.Request.Method)
            || context.Controller is not LibraryController
            || context.ActionDescriptor is not ControllerActionDescriptor action
            || action.MethodInfo.Name != nameof(LibraryController.DeleteItem)
            || !context.ActionArguments.TryGetValue("itemId", out var value)
            || value is not Guid itemId)
        {
            await next();
            return;
        }

        var libraryId = Plugin.Instance?.Configuration.MoviesLibraryId;
        if (libraryId is null || libraryId == Guid.Empty)
        {
            await next();
            return;
        }

        await _deletes.WaitAsync(context.HttpContext.RequestAborted);
        try
        {
            if (!TryDeleteMovieGroup(context, itemId, libraryId.Value))
            {
                await next();
            }
        }
        finally
        {
            _deletes.Release();
        }
    }

    private bool TryDeleteMovieGroup(ActionExecutingContext context, Guid itemId, Guid libraryId)
    {
        var principal = context.HttpContext.User;
        var userId = principal.GetUserId();
        // API keys and calls without an identified user retain Jellyfin's normal behavior.
        if (principal.GetIsApiKey() || userId == Guid.Empty || userManager.GetUserById(userId) is not { } user
            || libraryManager.GetItemById<Movie>(itemId, user) is not { PrimaryVersionId: null } primary
            || !libraryManager.GetCollectionFolders(primary).Any(folder => folder.Id == libraryId))
        {
            return false;
        }

        var alternateIds = GetAlternateIds(primary);
        if (alternateIds.Length == 0)
        {
            return false;
        }

        // Snapshot the graph before deleting anything. Children go before their primary.
        var targets = new List<(Movie Item, string Path)>();
        var seen = new HashSet<Guid>();
        var paths = new HashSet<string>(MovieFile.PathComparer);
        var roots = libraryManager.GetCollectionFolders(primary).Single(folder => folder.Id == libraryId).PhysicalLocations;
        if (AddTarget(primary, alternateIds) is { } problem)
        {
            context.Result = problem;
            return true;
        }

        IActionResult? AddTarget(Movie movie, Guid[] children)
        {
            if (!movie.CanDelete(user))
            {
                return new UnauthorizedResult();
            }

            if (!seen.Add(movie.Id) || !movie.IsFileProtocol || movie.IsStacked
                || !libraryManager.GetCollectionFolders(movie).Any(folder => folder.Id == libraryId)
                || !MovieFile.TryGetPath(movie.Path, roots, out var path) || !paths.Add(path))
            {
                return InvalidGroup();
            }

            foreach (var childId in children)
            {
                if (libraryManager.GetItemById<Movie>(childId, user) is not { } child)
                {
                    return new UnauthorizedResult();
                }

                if (child.PrimaryVersionId != movie.Id)
                {
                    return InvalidGroup();
                }

                if (AddTarget(child, GetAlternateIds(child)) is { } childProblem)
                {
                    return childProblem;
                }
            }

            targets.Add((movie, path));
            return null;
        }

        // Delete only the selected files. Their folders can also hold unrelated media.
        var completed = new List<Guid>(targets.Count);
        foreach (var target in targets)
        {
            try
            {
                MovieFile.Delete(target.Path);
                libraryManager.DeleteItem(target.Item, new DeleteOptions { DeleteFileLocation = false }, true);
                completed.Add(target.Item.Id);
                continue;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Delete failed for linked version {ItemId}", target.Item.Id);
            }

            var failure = new ProblemDetails
            {
                Title = "Jellyfin could not confirm deletion of every linked version.",
                Status = StatusCodes.Status409Conflict
            };
            failure.Extensions["completedItemIds"] = completed;
            failure.Extensions["unconfirmedItemId"] = target.Item.Id;
            failure.Extensions["unattemptedItemIds"] = targets.Skip(completed.Count + 1).Select(entry => entry.Item.Id).ToArray();
            context.Result = new ConflictObjectResult(failure);
            return true;
        }

        context.Result = new NoContentResult();
        return true;
    }

    private Guid[] GetAlternateIds(Movie movie) =>
        libraryManager.GetLinkedAlternateVersions(movie).Select(item => item.Id)
            .Concat(libraryManager.GetLocalAlternateVersionIds(movie))
            .Distinct()
            .ToArray();

    private static ConflictObjectResult InvalidGroup() => new(new ProblemDetails
    {
        Title = "The movie group contains a version that is not a distinct, supported file inside the configured library.",
        Status = StatusCodes.Status409Conflict
    });
}
