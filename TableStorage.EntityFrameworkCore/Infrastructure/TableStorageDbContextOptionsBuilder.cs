using Microsoft.EntityFrameworkCore;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public class TableStorageDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
{
    public virtual TableStorageDbContextOptionsBuilder ConfigureTables(Action<TableOptions> configureTables)
    {
        optionsBuilder.UseTableStorage(configureTables);
        return this;
    }
}
