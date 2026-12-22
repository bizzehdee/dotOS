#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>The controller's events (#64): each has a number, and the method <c>_Qxx</c> of the controller's device handles it.</summary>
    internal sealed class ControllerEvents
    {
        /// <summary>Events handled in one go; a controller that never runs out must not keep the thread.</summary>
        public const int MostAtOnce = 16;

        private const string HexDigits = "0123456789ABCDEF";

        private readonly AmlInterpreter _interpreter;
        private readonly IAmlHost _host;
        private readonly EmbeddedController _controller;
        private readonly AmlNode _node;

        public ControllerEvents(AmlInterpreter interpreter, IAmlHost host, EmbeddedController controller, AmlNode node)
        {
            _interpreter = interpreter;
            _host = host;
            _controller = controller;
            _node = node;
        }

        /// <summary>Handles what is pending. An event without a method is dropped, as nothing else can be done with it.</summary>
        public void Handle()
        {
            for (var i = 0; i < MostAtOnce; i++)
            {
                _host.Enter();
                var isEvent = _controller.TryQuery(out var number);
                _host.Leave();
                if (!isEvent)
                    return;
                var method = _node.Find("_Q" + HexDigits[number >> 4] + HexDigits[number & 0xF]);
                if (method == null)
                    continue;
                var result = _interpreter.Evaluate(method);
                if (result.Error != AmlError.None)
                    _host.LoadProblem(result.Error, result.Where.Length == 0 ? method.ToString() : result.Where);
            }
        }
    }
}
