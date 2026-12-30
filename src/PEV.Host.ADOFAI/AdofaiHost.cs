using System;
using System.Runtime.CompilerServices;
using PEV.Contracts.Lifecycle;

namespace PEV.Host.ADOFAI
{
    /// <summary>
    /// Root of the standard, game-version adapter layer. Every member is a live view or a thin
    /// adapter over native ADOFAI r150 state; the layer contains no shader, media, project or
    /// gameplay-policy semantics and never registers itself into the micro-kernel.
    /// </summary>
    public interface IAdofaiHost
    {
        IDecorationHost Decorations { get; }
        IParticleHost Particles { get; }
        ITextDecorationHost Texts { get; }
        IFloorHost Floors { get; }
        IPlanetHost Planets { get; }
        IControllerHost Controller { get; }
        IConductorHost Conductor { get; }
        ICameraHost Camera { get; }
        IMiscHost Misc { get; }

        /// <summary>Alias of Controller as the narrow tile-size query for consumers that need only geometry.</summary>
        ITileSizeQuery Tiles { get; }
    }

    /// <summary>
    /// Stateless static entry to the standard host layer. Use <see cref="For(ICoreServices)"/> when
    /// UID lookup is needed: that instance resolves an EventUid through the core's generic
    /// IDecorationVisualHost and then enters this layer by GameObject. The static Default instance
    /// intentionally has no UID-to-object binding and returns false for UID lookup.
    /// </summary>
    public static class AdofaiHost
    {
        private static readonly ConditionalWeakTable<ICoreServices, AdofaiHostImpl> Bound =
            new ConditionalWeakTable<ICoreServices, AdofaiHostImpl>();

        public static IAdofaiHost Default { get; } = new AdofaiHostImpl(null);

        public static IAdofaiHost For(ICoreServices services)
        {
            if (services == null) throw new ArgumentNullException(nameof(services));
            return Bound.GetValue(services, value => new AdofaiHostImpl(value));
        }
    }

    internal sealed class AdofaiHostImpl : IAdofaiHost
    {
        private readonly IDecorationHost _decorations;

        internal AdofaiHostImpl(ICoreServices services)
        {
            _decorations = new DecorationHostImpl(services);
            Particles = new ParticleHostImpl(_decorations);
            Texts = new TextDecorationHostImpl(_decorations);
            Floors = new FloorHostImpl();
            Planets = new PlanetHostImpl();
            Controller = new ControllerHostImpl();
            Conductor = new ConductorHostImpl();
            Camera = new CameraHostImpl();
            Misc = new MiscHostImpl();
        }

        public IDecorationHost Decorations => _decorations;
        public IParticleHost Particles { get; }
        public ITextDecorationHost Texts { get; }
        public IFloorHost Floors { get; }
        public IPlanetHost Planets { get; }
        public IControllerHost Controller { get; }
        public IConductorHost Conductor { get; }
        public ICameraHost Camera { get; }
        public IMiscHost Misc { get; }
        public ITileSizeQuery Tiles => Controller;
    }
}
