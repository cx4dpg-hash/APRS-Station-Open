using System;

namespace AprsStation.Bridge
{
    /// <summary>Evaluacion de la ventana de callbacks del puente. La cuenta esperada se calcula con el tiempo REAL transcurrido desde la ventana anterior, no con los 5 s nominales: si el hilo que
    /// escribe las estadisticas se retrasa (la ventana dura 11 s en vez de 5) los callbacks del driver se acumulan con normalidad y no es una interrupcion de audio. Un deficit real
    /// (menos callbacks de los que tocan en el tiempo transcurrido) o un exceso real siguen detectandose. Archivo independiente y sin dependencias para poder probarse.</summary>
    public static class CallbackWindow
    {
        /// <summary>Callbacks que deben llegar en <paramref name="elapsedSeconds"/> con la frecuencia y el bufer dados.</summary>
        public static double Expected(double sampleRate, double bufferSize, double elapsedSeconds)
        {
            return bufferSize <= 0 || elapsedSeconds <= 0 ? 0 : sampleRate / bufferSize * elapsedSeconds;
        }

        /// <summary>true si la cuenta de la ventana se aparta de la esperada mas que la tolerancia (fraccion, p. ej. 0,10). Con una ventana sin duracion util no se juzga.</summary>
        public static bool OutOfRange(int callbacks, double expected, double tolerance)
        {
            return expected > 0 && Math.Abs(callbacks - expected) > tolerance * expected;
        }
    }
}
