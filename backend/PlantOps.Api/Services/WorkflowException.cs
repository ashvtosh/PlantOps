using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace PlantOps.Api.Services;

public sealed class WorkflowException(string message, int statusCode = 409) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class WorkflowExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not WorkflowException workflow) return false;
        context.Response.StatusCode = workflow.StatusCode;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = workflow.StatusCode, Title = "The requested workflow action could not be completed.", Detail = workflow.Message
        }, cancellationToken);
        return true;
    }
}
