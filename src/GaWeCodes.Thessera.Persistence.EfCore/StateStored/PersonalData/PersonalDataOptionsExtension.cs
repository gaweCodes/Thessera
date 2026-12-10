using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataOptionsExtension : IDbContextOptionsExtension
{
    public DbContextOptionsExtensionInfo Info => field ??= new ExtensionInfo(this);

    public static void Apply(DbContextOptionsBuilder builder, IPersonalDataProtector protector)
    {
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(
            builder.Options.FindExtension<PersonalDataOptionsExtension>() ?? new PersonalDataOptionsExtension());
        builder.AddInterceptors(new PersonalDataMaterializationInterceptor(protector));
    }

    public void ApplyServices(IServiceCollection services)
    {
        services.TryAddSingleton<PersonalDataParameterRegistry>();
        new EntityFrameworkServicesBuilder(services)
            .TryAdd<IConventionSetPlugin, ConventionSetPlugin>(static provider =>
                new ConventionSetPlugin(provider.GetRequiredService<PersonalDataParameterRegistry>()))
            .TryAdd<IParameterBindingFactory, PersonalDataParameterBindingFactory>(static provider =>
                new PersonalDataParameterBindingFactory(provider.GetRequiredService<PersonalDataParameterRegistry>()));
    }

    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ConventionSetPlugin(PersonalDataParameterRegistry parameters) : IConventionSetPlugin
    {
        public ConventionSet ModifyConventions(ConventionSet conventionSet)
        {
            ArgumentNullException.ThrowIfNull(conventionSet);

            conventionSet.ModelFinalizingConventions.Insert(0, new PersonalDataConvention(parameters));
            return conventionSet;
        }
    }

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => "using Thessera personal data protection ";

        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) =>
            debugInfo["Thessera:PersonalData"] = "1";
    }
}
