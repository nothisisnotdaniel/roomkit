namespace RoomKit;

/// <summary><c>GET|HEAD /api/doctor</c>: the factory's health problems from <see cref="DoctorCheck"/>, through
/// <see cref="DoctorRunner"/> (requests that come while a check runs share it). Read-only, <c>no-store</c>, no
/// parameters (a query string is ignored and never becomes a path or an argument).</summary>
internal static class DoctorEndpoint
{
    public const string Route = "/api/doctor";

    public static void Map(WebApplication app)
    {
        app.MapMethods(Route, [HttpMethods.Get, HttpMethods.Head], async (DoctorRunner doctor, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(await doctor.Check().WaitAsync(context.RequestAborted));
        });
    }
}
