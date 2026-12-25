using Xunit;

// CLI 执行与恢复共用全局隔离区写入互斥量；测试串行运行，避免并行测试类之间人为争用互斥量。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
