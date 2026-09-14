using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO.Ports;
using System.Collections;
using System.Threading;
using System.Windows.Forms;

namespace ARIO_MR_Sample_Program_KOR
{
    class SerialCommunication
    {
        public ArrayList Serial_Buf_Arr = new ArrayList();
        private SerialPort Sp = new SerialPort();

        //--------------------------------------------------------
        //        Comport Open        
        //--------------------------------------------------------
        public string Comport_Open(string port, string baud, string databits, string parity, string stop)
        {
            try
            {
                Sp.PortName = port;
                Sp.BaudRate = int.Parse(baud);
                Sp.DataBits = int.Parse(databits);
                Sp.Parity = (Parity)Enum.Parse(typeof(Parity), parity);
                Sp.StopBits = (StopBits)Enum.Parse(typeof(StopBits), stop);

                if (!Sp.IsOpen)
                {
                    Sp.Open();
                }
                if (Sp.IsOpen)
                {

                    return "Success Port Open";
                }

                else
                {
                    return "Fail Port Open";
                }

            }
            catch (Exception ex)
            {
                MessageBox.Show("Fail Port Open");
                throw ex;
            }
        }

        //--------------------------------------------------------
        //        Receiving part       
        //--------------------------------------------------------
        public void Reference(int number)
        {
            byte[] buf = new byte[number];
        }

        public string Response_String;
        public byte[] Response;
        public bool RcvSerialComm()
        {

            try
            {
                if (Sp.IsOpen)
                {
                    int nbyte = Sp.BytesToRead;
                    byte[] rbuff = new byte[nbyte];
                    if (nbyte > 0)
                    {
                        Sp.Read(rbuff, 0, nbyte);
                    }
                    Response = rbuff;
                    Response_String = BitConverter.ToString(rbuff);

                    Serial_Buf_Arr.Clear();
                    for (int i = 0; i < nbyte; i++)
                    {
                        Serial_Buf_Arr.Add(rbuff[i]);
                    }
                    
                }
                return true;

            }
            catch (Exception ex)
            {
                Serial_Buf_Arr.Clear();
                throw ex;

            }
        }

        //--------------------------------------------------------
        //        Port status check
        //--------------------------------------------------------
        public bool IsOpened()
        {
            return Sp.IsOpen;
        }

        //--------------------------------------------------------
        //        Received buff count         
        //--------------------------------------------------------
        public int RcvCnt()
        {

            return Serial_Buf_Arr.Count;

        }

        //--------------------------------------------------------
        //        Received buff clear
        //--------------------------------------------------------
        public void RcvBuffClear()
        {

            Serial_Buf_Arr.Clear();
        }

        //--------------------------------------------------------
        //        Sending part
        //--------------------------------------------------------
        public void SendSerialComm(byte[] SendComm_Packet, int len)
        {
            try
            {
                if (Sp.IsOpen)
                    Sp.Write(SendComm_Packet, 0, len);
                //Console.WriteLine("Sending Completed");
                Thread.Sleep(100);
            }
            catch (Exception ex)
            {
                throw ex;
            }
        }

        //--------------------------------------------------------
        //        Port close
        //--------------------------------------------------------
        public void CloseSerialComm()

        {
            try
            {
                if (Sp != null)
                    Sp.Close();
            }
            catch (Exception ex)
            {
                throw ex;
            }
        }

        //--------------------------------------------------------
        //        Serial port dispose
        //--------------------------------------------------------
        public void Dispose()
        {
            if (Serial_Buf_Arr.Count > 0)
            {
                Serial_Buf_Arr.Clear();
            }
            if (Sp != null)
                Sp.Dispose();
        }
    }
}
