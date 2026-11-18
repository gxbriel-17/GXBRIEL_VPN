using Xunit;

// Every test shares one WPF Application/Dispatcher; async tests must not overlap other windows.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
