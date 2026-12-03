using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace AlertasMP
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Habilitar TLS 1.2 para conexiones HTTPS con Mercado Pago en .NET Framework 4.x
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768;

            bool createdNew;
            using (var mutex = new Mutex(true, "Global\\AlertasMercadoPago_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "Alertas Mercado Pago ya está abierto.\nBuscá el ícono azul ($) al lado del reloj de Windows.",
                        "Alertas Mercado Pago",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                    return;
                }

                bool startMinimized = false;
                if (args != null)
                {
                    foreach (string arg in args)
                    {
                        if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                        {
                            startMinimized = true;
                        }
                    }
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    Application.Run(new MainForm(startMinimized));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "Error al iniciar Alertas Mercado Pago:\n\n" + ex.Message,
                        "Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                }
            }
        }
    }
}
