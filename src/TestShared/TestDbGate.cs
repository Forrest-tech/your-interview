/// <summary>
/// 测试库门控。REQUIRE_TEST_DB=1 时,测试库不可达 = 失败,绝不静默通过
/// (否则 426 个 "if (!_available) return;" 会把缺库的运行全部记为绿)。
/// 未设置该变量时保持原行为:不可达则跳过(本地无库时仍可跑纯单测)。
/// 通过 csproj 的 Compile Include 链接进各测试项目(全局命名空间,无需 using)。
/// </summary>
public static class TestDbGate
{
    public static bool Required => Environment.GetEnvironmentVariable("REQUIRE_TEST_DB") == "1";

    public static void Check(bool available, Exception? cause = null)
    {
        if (available || !Required) return;
        throw new InvalidOperationException(
            "REQUIRE_TEST_DB=1 但测试库不可达(检查 TEST_DB_CONNECTION 与 docker-compose.test.yml 的 5434 端口)。",
            cause);
    }
}
