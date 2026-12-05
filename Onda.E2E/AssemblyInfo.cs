using Xunit;

// E2E sobe apps, navegadores e mídia; rodar em paralelo disputa CPU e torna
// timeouts intermitentes. A suíte é pequena o suficiente para rodar em série.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
