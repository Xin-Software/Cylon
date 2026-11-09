using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework.Middleware;

namespace Xin.Libs.Framework;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCommandHandlersFromAssembly(
        this IServiceCollection services,
        Assembly assembly
    )
    {
        var handlerTypes = assembly
            .GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false });

        foreach (var handlerType in handlerTypes)
        {
            var handlerInterfaces = handlerType
                .GetInterfaces()
                .Where(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommandHandler<,>)
                );

            foreach (var handlerInterface in handlerInterfaces)
            {
                services.AddScoped(handlerInterface, handlerType);
            }
        }

        return services;
    }

    public static IServiceCollection AddQueryHandlersFromAssembly(
        this IServiceCollection services,
        Assembly assembly
    )
    {
        var handlerTypes = assembly
            .GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false });

        foreach (var handlerType in handlerTypes)
        {
            var handlerInterfaces = handlerType
                .GetInterfaces()
                .Where(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQueryHandler<,>)
                );

            foreach (var handlerInterface in handlerInterfaces)
            {
                services.AddScoped(handlerInterface, handlerType);
            }
        }

        return services;
    }

    public static IServiceCollection AddEventHandlersFromAssembly(
        this IServiceCollection services,
        Assembly assembly
    )
    {
        var handlerTypes = assembly
            .GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false });

        foreach (var handlerType in handlerTypes)
        {
            var handlerInterfaces = handlerType
                .GetInterfaces()
                .Where(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEventHandler<>)
                );

            foreach (var handlerInterface in handlerInterfaces)
            {
                var eventType = handlerInterface.GetGenericArguments()[0];

                services.AddKeyedScoped(typeof(IEventHandler), eventType, handlerType);
            }
        }

        return services;
    }

    public static IServiceCollection AddApplicationFrameworkServices(
        this IServiceCollection services
    )
    {
        services.AddScoped<ICommandBus, CommandBus>();
        services.AddScoped<IQueryBus, QueryBus>();
        services.AddScoped<IEventSink, EventSink>();
        services.AddScoped<IUnitOfWorkExecutionContext, UnitOfWorkExecutionContext>();

        return services;
    }

    public static IServiceCollection AddApplicationFrameworkMiddleware(
        this IServiceCollection services
    )
    {
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(AfterCommitActionsMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));

        return services;
    }
}
