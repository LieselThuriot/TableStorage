using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public class EntityFrameworkTableStorageServicesBuilder(IServiceCollection serviceCollection) : EntityFrameworkServicesBuilder(serviceCollection)
{
}
