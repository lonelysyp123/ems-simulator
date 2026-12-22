using EssSimulator.Core;
using EssSimulator.EssSimModelApi.Mappers;
using System;

namespace EssSimulator.Display
{
    public class BreakerCommand : ICommand
    {
        public string Name => "breaker";
        public string Description => "breaker 操控命令 (set)";

        public CommandResult Execute(string[] args)
        {
            if (args.Length != 2)
                return CommandResult.Fail("用法: breaker <operation> <state>");

            if (!bool.TryParse(args[1], out var flag))
                return CommandResult.Fail("请输入有效的布尔值 (true/false)");

            if (args[0] == "set")
            {
                return DeviceControlFacade.TrySetMainBreaker(flag, out var message)
                    ? CommandResult.Ok($"执行成功: {message}")
                    : CommandResult.Fail(message);
            }

            return CommandResult.Fail("操作命令参数不正确，仅支持 set");
        }
    }
}
