using FluentAssertions;
using YourInterview.Services.Knowledge.Application;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// 票16(COD-10c)boundary 补测(总纲第七节):分类/复习四组校验器的边界类别 ——
/// 空/null、空集合、超长上限±1(分类名 100、批上限 1000/5000、单日计数
/// 1..100000)、特殊字符/Unicode、0 与负数、日期时区临界(月末/年末/闰日/
/// 不存在的日期)。文件类不适用(本票 API 无文件入参),理由见交付报告。
/// 校验器为纯函数,不依赖 DB。
/// </summary>
public sealed class TechStackLocalDataBoundaryTests
{
    private static readonly Guid User = Guid.NewGuid();

    private static bool HasError<T>(FluentValidation.AbstractValidator<T> v, T cmd, string prop)
        => v.Validate(cmd).Errors.Any(e => e.PropertyName.StartsWith(prop));

    // ---------- 新增分类 ----------

    [Fact] // boundary: 空/null —— 空串/纯空白拒(NotEmpty 语义)
    public void AddCategory_EmptyOrWhitespace_Rejected()
    {
        var v = new AddCustomCategoryCommandValidator();
        HasError(v, new AddCustomCategoryCommand(User, ""), "Name").Should().BeTrue();
        HasError(v, new AddCustomCategoryCommand(User, "   "), "Name").Should().BeTrue();
    }

    [Fact] // boundary: 超长上限±1 —— 100 放行、101 拒(与 Topic 上限同口径)
    public void AddCategory_NameLengthBoundary()
    {
        var v = new AddCustomCategoryCommandValidator();
        HasError(v, new AddCustomCategoryCommand(User, new string('a', 100)), "Name").Should().BeFalse();
        HasError(v, new AddCustomCategoryCommand(User, new string('a', 101)), "Name").Should().BeTrue();
    }

    [Fact] // boundary: Unicode —— 中文+emoji 分类名合法放行
    public void AddCategory_Unicode_Accepted()
    {
        var v = new AddCustomCategoryCommandValidator();
        HasError(v, new AddCustomCategoryCommand(User, "微服务 🎯"), "Name").Should().BeFalse();
    }

    // ---------- 改名（票83：RenameTopic 此前无校验器，超长直达列宽爆 DB 异常） ----------

    [Fact] // boundary: 超长上限±1 —— 新名 100 放行、101/200 拒（与 Add/Topic 同口径）
    public void RenameTopic_NameLengthBoundary()
    {
        var v = new RenameTopicCommandValidator();
        HasError(v, new RenameTopicCommand(User, "Old", new string('a', 100)), "NewName").Should().BeFalse();
        HasError(v, new RenameTopicCommand(User, "Old", new string('a', 101)), "NewName").Should().BeTrue();
        HasError(v, new RenameTopicCommand(User, "Old", new string('a', 200)), "NewName").Should().BeTrue();
    }

    [Fact] // boundary: 空/纯空白 —— 新名空拒
    public void RenameTopic_EmptyOrWhitespace_Rejected()
    {
        var v = new RenameTopicCommandValidator();
        HasError(v, new RenameTopicCommand(User, "Old", ""), "NewName").Should().BeTrue();
        HasError(v, new RenameTopicCommand(User, "Old", "   "), "NewName").Should().BeTrue();
    }

    [Fact] // boundary: Unicode —— 中文+emoji 新名合法放行（计数口径 .NET String.Length，astral 计 2，与前端一致）
    public void RenameTopic_Unicode_Accepted()
    {
        var v = new RenameTopicCommandValidator();
        HasError(v, new RenameTopicCommand(User, "Old", "微服务 🎯"), "NewName").Should().BeFalse();
        // 50 个 emoji = 100 个 UTF-16 单元恰上限放行；51 个 = 102 拒
        HasError(v, new RenameTopicCommand(User, "Old", string.Concat(Enumerable.Repeat("🎯", 50))), "NewName").Should().BeFalse();
        HasError(v, new RenameTopicCommand(User, "Old", string.Concat(Enumerable.Repeat("🎯", 51))), "NewName").Should().BeTrue();
    }

    [Fact] // 票83/票75 同族口径：超长文案必须含上限数字 100（Add / Rename 两入口一致；Import 入口已随 S30 Part B 移除）
    public void CategoryValidators_TooLongMessageContainsLimit()
    {
        new AddCustomCategoryCommandValidator().Validate(
                new AddCustomCategoryCommand(User, new string('a', 101)))
            .Errors.Should().Contain(e => e.ErrorMessage.Contains("100"));
        new RenameTopicCommandValidator().Validate(
                new RenameTopicCommand(User, "Old", new string('a', 101)))
            .Errors.Should().Contain(e => e.ErrorMessage.Contains("100"));
    }

    // ---------- 导入分类 ----------

    // ---------- 导入复习 ----------

}
