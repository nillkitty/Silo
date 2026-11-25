using System.IO;
using System.Reflection;
using NUnit.Framework;
using Silo.Providers.Reflection;

namespace Silo.Tests;

public class ReflectionFilterTests
{
    private sealed class Sample
    {
        public string Name { get; set; } = string.Empty;

        public event Action? Changed;

        public Func<int> Closure(int x) => () => x + 1;

        public async Task<int> WorkAsync() => await Task.FromResult(Name.Length);

        public void Raise() => Changed?.Invoke();
    }

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Test]
    public void WrittenTypesAndMembersAreKept()
    {
        Assert.Multiple(() =>
                        {
                            Assert.That(new CompilerGeneratedTypeFilter().IsIgnore(typeof(Sample)), Is.False);
                            Assert.That(new CompilerGeneratedPropertyFilter().IsIgnore(typeof(Sample).GetProperty(nameof(Sample.Name))!), Is.False);
                            Assert.That(new CompilerGeneratedEventFilter().IsIgnore(typeof(Sample).GetEvent(nameof(Sample.Changed))!), Is.False);
                            Assert.That(new CompilerGeneratedMethodFilter().IsIgnore(typeof(Sample).GetMethod(nameof(Sample.Closure))!), Is.False);
                            Assert.That(new CompilerGeneratedConstructorFilter().IsIgnore(typeof(Sample).GetConstructors(All).Single()), Is.False);
                        });
    }

    [Test]
    public void CompilerMadeTypesAndMembersAreIgnored()
    {
        var nested = typeof(Sample).GetNestedTypes(All);
        var fields = typeof(Sample).GetFields(All);
        var methods = typeof(Sample).GetMethods(All);

        Assert.Multiple(() =>
                        {
                            // the closure's display class and the async method's state machine
                            Assert.That(nested, Is.Not.Empty);
                            Assert.That(nested.All(new CompilerGeneratedTypeFilter().IsIgnore), Is.True);
                            // the property's backing field (the event's field is named as the event, but marked compiler-generated)
                            Assert.That(fields.All(new CompilerGeneratedFieldFilter().IsIgnore), Is.True);
                            // the accessors
                            Assert.That(methods.Where(m => m.IsSpecialName).All(new CompilerGeneratedMethodFilter().IsIgnore), Is.True);
                            Assert.That(methods.Where(m => !m.IsSpecialName && !m.Name.Contains('<')).Any(new CompilerGeneratedMethodFilter().IsIgnore), Is.False);
                        });
    }

    [Test]
    public void AnAssemblyReferenceHandsTheProviderWhatItResolves()
    {
        var path = typeof(Sample).Assembly.Location;
        Assert.Multiple(() =>
                        {
                            Assert.That(AssemblyReference.FromPath(path).GetAssembly(), Is.TypeOf<FileInfo>());
                            Assert.That(AssemblyReference.FromName("System.Text.Json").GetAssembly(), Is.TypeOf<AssemblyName>());
                            Assert.That(AssemblyReference.From(typeof(Sample).Assembly).ToString(), Is.EqualTo(typeof(Sample).Assembly.FullName));
                        });
    }
}
