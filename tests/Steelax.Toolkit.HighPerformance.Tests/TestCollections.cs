using JetBrains.Annotations;

namespace Steelax.Toolkit.HighPerformance.Tests;

[PublicAPI]
public static class TestCollections
{
    public const string Sequential = "Sequential";
    
    [CollectionDefinition(Sequential, DisableParallelization = true)]
    public class SequentialCollectionDefinition;
}