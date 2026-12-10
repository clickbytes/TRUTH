namespace Truth.Catalogue;

public static class TaskRoutes
{
    public static IEndpointRouteBuilder MapTaskRoutes(this IEndpointRouteBuilder app, CatalogueTaskStore store)
    {
        app.MapGet("/api/tasks", () => Results.Ok(store.List()));
        app.MapPost("/api/tasks", (CreateTaskRequest? request) =>
        {
            try
            {
                var task = store.Create(request);
                return Results.Created($"/api/tasks/{task.Id}", task);
            }
            catch (CatalogueTaskConflictException ex) { return Results.Conflict(new { error = "conflict", message = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = "invalid_request", message = ex.Message }); }
        });
        app.MapPost("/api/tasks/claim", (ClaimTaskRequest? request) =>
        {
            try
            {
                var task = store.Claim(request);
                return task is null ? Results.NoContent() : Results.Ok(task);
            }
            catch (CatalogueTaskConflictException ex) { return Results.Conflict(new { error = "conflict", message = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = "invalid_request", message = ex.Message }); }
        });
        app.MapPost("/api/tasks/{id}/close", (string id, CloseTaskRequest? request) =>
        {
            try { return Results.Ok(store.Close(id, request)); }
            catch (CatalogueTaskNotFoundException ex) { return Results.NotFound(new { error = "task_not_found", message = ex.Message }); }
            catch (CatalogueTaskConflictException ex) { return Results.Conflict(new { error = "conflict", message = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = "invalid_request", message = ex.Message }); }
        });
        return app;
    }
}
