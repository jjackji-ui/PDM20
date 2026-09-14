using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections;

namespace ARIO_MR_Sample_Program_KOR
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

        SerialCommunication GoSerial = new SerialCommunication();
        CRC16_GEN CRC_Gen = new CRC16_GEN();
        public static int Port_num = 0;

        public byte[] Moudle_Read = new byte[8] { 0x01, 0x04, 0x07, 0xd1, 0x00, 0x05, 0x61, 0x44 };
        public byte[] Digital_Module_Out = new byte[8] { 0x01, 0x06, 0x07, 0xd0, 0x00, 0x00, 0x00, 0x00 };
        
        private void Form1_Load(object sender, EventArgs e)
        {
            //-------------------통신 파라미터 설정 구성--------------------//  
            string[] Comlist = System.IO.Ports.SerialPort.GetPortNames();
            if (Comlist.Length > 0)
            {
                Port_CB.Items.AddRange(Comlist);
                Port_CB.SelectedIndex = 0;
            }

            Baud_CB.Items.Add("9600");
            Baud_CB.Items.Add("19200");
            Baud_CB.Items.Add("38400");
            Baud_CB.Items.Add("57600");
            Baud_CB.Items.Add("115200");
            Baud_CB.SelectedIndex = 0;
            //-------------------통신 파라미터 설정 구성--------------------//  
            
            AOV_Ch1.Text = "0";
            AOV_Ch2.Text = "0";
            AOV_Ch3.Text = "0";
            AOV_Ch4.Text = "0";
        }
        //-------------------포트 오픈 버튼--------------------//  
        private void Open_Btn_Click(object sender, EventArgs e)
        {
            string port = Port_CB.SelectedItem.ToString();
            Port_num = Int32.Parse(port.Replace("COM", string.Empty));
            string Baud_S = Baud_CB.SelectedItem.ToString();
            bool Open_check = GoSerial.IsOpened();
          

            if(Open_check == false)
            {
                //디지털 출력 초기화
                byte[] Dig_ini = new byte[8] { 0x01, 0x06, 0x07, 0xd0, 0x00, 0x00, 0x89, 0x47 };
                Array.Copy(Dig_ini, Digital_Module_Out, 8);
                PortStateTextbox.Text = GoSerial.Comport_Open(port, Baud_S, "8", "0", "1");
                GoSerial.SendSerialComm(Dig_ini, Dig_ini.Length);
                DON_Bit0_lb.BackColor = Color.Silver;
                DON_Bit1_lb.BackColor = Color.Silver;
                DON_Bit2_lb.BackColor = Color.Silver;
                DON_Bit3_lb.BackColor = Color.Silver;
                DON_Bit4_lb.BackColor = Color.Silver;
                DON_Bit5_lb.BackColor = Color.Silver;
                DON_Bit6_lb.BackColor = Color.Silver;
                DON_Bit7_lb.BackColor = Color.Silver;
                DOP_Bit0_lb.BackColor = Color.Silver;
                DOP_Bit1_lb.BackColor = Color.Silver;
                DOP_Bit2_lb.BackColor = Color.Silver;
                DOP_Bit3_lb.BackColor = Color.Silver;
                DOP_Bit4_lb.BackColor = Color.Silver;
                DOP_Bit5_lb.BackColor = Color.Silver;
                DOP_Bit6_lb.BackColor = Color.Silver;
                DOP_Bit7_lb.BackColor = Color.Silver;
                //디지털 출력 초기화

                //아날로그 출력 초기화
                AOV_Ch1.Text = "0";
                AOV_Ch2.Text = "0";
                AOV_Ch3.Text = "0";
                AOV_Ch4.Text = "0";
                byte[] Ana_ini_Ch1 = new byte[8] { 0x01, 0x06, 0x07, 0xd1, 0x00, 0x00, 0xd8, 0x87 };
                GoSerial.SendSerialComm(Ana_ini_Ch1, Ana_ini_Ch1.Length);
                AOV_Bit0_lb.BackColor = Color.Silver;

                byte[] Ana_ini_Ch2 = new byte[8] { 0x01, 0x06, 0x07, 0xd2, 0x00, 0x00, 0x28, 0x87 };
                GoSerial.SendSerialComm(Ana_ini_Ch2, Ana_ini_Ch2.Length);
                AOV_Bit1_lb.BackColor = Color.Silver;

                byte[] Ana_ini_Ch3 = new byte[8] { 0x01, 0x06, 0x07, 0xd3, 0x00, 0x00, 0x79, 0x47 };
                GoSerial.SendSerialComm(Ana_ini_Ch3, Ana_ini_Ch3.Length);
                AOV_Bit2_lb.BackColor = Color.Silver;

                byte[] Ana_ini_Ch4 = new byte[8] { 0x01, 0x06, 0x07, 0xd4, 0x00, 0x00, 0xc8, 0x86 };
                GoSerial.SendSerialComm(Ana_ini_Ch4, Ana_ini_Ch4.Length);
                AOV_Bit3_lb.BackColor = Color.Silver;
                //아날로그 출력 초기화
                Open_Btn.Enabled = false;
            }
            else if(Open_check == true)
            {
                MessageBox.Show("Port is currently opened");
            }
            timer1.Start();
        }
        //-------------------포트 오픈 버튼--------------------//  

        //-------------------포트 클로즈 버튼--------------------//  
        private void Close_btn_Click(object sender, EventArgs e)
        {
            timer1.Stop();
            GoSerial.CloseSerialComm();
            GoSerial.Dispose();
            PortStateTextbox.Text = "Port Close";
            Open_Btn.Enabled = true;

            DIN_Bit0_lb.BackColor = Color.Silver;
            DIN_Bit1_lb.BackColor = Color.Silver;
            DIN_Bit2_lb.BackColor = Color.Silver;
            DIN_Bit3_lb.BackColor = Color.Silver;
            DIN_Bit4_lb.BackColor = Color.Silver;
            DIN_Bit5_lb.BackColor = Color.Silver;
            DIN_Bit6_lb.BackColor = Color.Silver;
            DIN_Bit7_lb.BackColor = Color.Silver;
            DIP_Bit0_lb.BackColor = Color.Silver;
            DIP_Bit1_lb.BackColor = Color.Silver;
            DIP_Bit2_lb.BackColor = Color.Silver;
            DIP_Bit3_lb.BackColor = Color.Silver;
            DIP_Bit4_lb.BackColor = Color.Silver;
            DIP_Bit5_lb.BackColor = Color.Silver;
            DIP_Bit6_lb.BackColor = Color.Silver;
            DIP_Bit7_lb.BackColor = Color.Silver;

            DON_Bit0_lb.BackColor = Color.Silver;
            DON_Bit1_lb.BackColor = Color.Silver;
            DON_Bit2_lb.BackColor = Color.Silver;
            DON_Bit3_lb.BackColor = Color.Silver;
            DON_Bit4_lb.BackColor = Color.Silver;
            DON_Bit5_lb.BackColor = Color.Silver;
            DON_Bit6_lb.BackColor = Color.Silver;
            DON_Bit7_lb.BackColor = Color.Silver;
            DOP_Bit0_lb.BackColor = Color.Silver;
            DOP_Bit1_lb.BackColor = Color.Silver;
            DOP_Bit2_lb.BackColor = Color.Silver;
            DOP_Bit3_lb.BackColor = Color.Silver;
            DOP_Bit4_lb.BackColor = Color.Silver;
            DOP_Bit5_lb.BackColor = Color.Silver;
            DOP_Bit6_lb.BackColor = Color.Silver;
            DOP_Bit7_lb.BackColor = Color.Silver;

            AIV_Bit0_lb.BackColor = Color.Silver;
            AIV_Bit1_lb.BackColor = Color.Silver;
            AIV_Bit2_lb.BackColor = Color.Silver;
            AIV_Bit3_lb.BackColor = Color.Silver;

            AOV_Bit0_lb.BackColor = Color.Silver;
            AOV_Bit1_lb.BackColor = Color.Silver;
            AOV_Bit2_lb.BackColor = Color.Silver;
            AOV_Bit3_lb.BackColor = Color.Silver;
        }
        //-------------------포트 클로즈 버튼--------------------//  



        //-------------------디지털 NPN입력 채널 1 On 버튼 이벤트--------------------//  
        private void DON_Bit0_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 0, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm()==true)
                DON_Bit0_lb.BackColor = Color.Lime;
            else DON_Bit0_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 1 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 1 Off 버튼 이벤트--------------------//  
        private void DON_Bit0_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 0, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit0_lb.BackColor = Color.Silver;
            else DON_Bit0_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 1 Off 버튼 이벤트--------------------//  

        //-------------------디지털 NPN입력 채널 2 On 버튼 이벤트--------------------//  
        private void DON_Bit1_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 1, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit1_lb.BackColor = Color.Lime;
            else DON_Bit1_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 2 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 2 Off 버튼 이벤트--------------------//  
        private void DON_Bit1_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 1, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit1_lb.BackColor = Color.Silver;
            else DON_Bit1_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 2 Off 버튼 이벤트--------------------//  

        //-------------------디지털 NPN입력 채널 3 On 버튼 이벤트--------------------//  
        private void DON_Bit2_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 2, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit2_lb.BackColor = Color.Lime;
            else DON_Bit2_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 3 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 3 Off 버튼 이벤트--------------------//  
        private void DON_Bit2_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 2, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit2_lb.BackColor = Color.Silver;
            else DON_Bit2_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 3 Off 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 4 On 버튼 이벤트--------------------//  
        private void DON_Bit3_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 3, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit3_lb.BackColor = Color.Lime;
            else DON_Bit3_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 4 On 버튼 이벤트--------------------//  

        //-------------------디지털 NPN입력 채널 4 Off 버튼 이벤트--------------------//  
        private void DON_Bit3_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 3, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit3_lb.BackColor = Color.Silver;
            else DON_Bit3_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 4 Off 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 5 On 버튼 이벤트--------------------//  
        private void DON_Bit4_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 4, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit4_lb.BackColor = Color.Lime;
            else DON_Bit4_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 5 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 5 Off 버튼 이벤트--------------------//  
        private void DON_Bit4_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 4, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit4_lb.BackColor = Color.Silver;
            else DON_Bit4_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 5 Off 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 6 On 버튼 이벤트--------------------//  
        private void DON_Bit5_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 5, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit5_lb.BackColor = Color.Lime;
            else DON_Bit5_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 6 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 6 Off 버튼 이벤트--------------------//  
        private void DON_Bit5_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 5, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit5_lb.BackColor = Color.Silver;
            else DON_Bit5_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 6 Off 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 7 On 버튼 이벤트--------------------//  
        private void DON_Bit6_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 6, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit6_lb.BackColor = Color.Lime;
            else DON_Bit6_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 7 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 7 Off 버튼 이벤트--------------------//  
        private void DON_Bit6_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 6, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit6_lb.BackColor = Color.Silver;
            else DON_Bit6_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 7 Off 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 8 On 버튼 이벤트--------------------//  
        private void DON_Bit7_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 7, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit7_lb.BackColor = Color.Lime;
            else DON_Bit7_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 NPN입력 채널 8 On 버튼 이벤트--------------------//  


        //-------------------디지털 NPN입력 채널 8 Off 버튼 이벤트--------------------//  
        private void DON_Bit7_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(4, 7, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DON_Bit7_lb.BackColor = Color.Silver;
            else DON_Bit7_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 NPN입력 채널 8 Off 버튼 이벤트--------------------//  



        //-------------------디지털 PNP입력 채널 1 On 버튼 이벤트--------------------//  
        private void DOP_Bit0_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 0, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit0_lb.BackColor = Color.Lime;
            else DOP_Bit0_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 1 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 1 Off 버튼 이벤트--------------------//  
        private void DOP_Bit0_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 0, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit0_lb.BackColor = Color.Silver;
            else DOP_Bit0_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 1 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 2 On 버튼 이벤트--------------------//  
        private void DOP_Bit1_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 1, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit1_lb.BackColor = Color.Lime;
            else DOP_Bit1_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 2 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 2 Off 버튼 이벤트--------------------//  
        private void DOP_Bit1_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 1, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit1_lb.BackColor = Color.Silver;
            else DOP_Bit1_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 2 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 3 On 버튼 이벤트--------------------//  
        private void DOP_Bit2_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 2, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit2_lb.BackColor = Color.Lime;
            else DOP_Bit2_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 3 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 3 Off 버튼 이벤트--------------------//  
        private void DOP_Bit2_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 2, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit2_lb.BackColor = Color.Silver;
            else DOP_Bit2_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 3 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 4 On 버튼 이벤트--------------------//  
        private void DOP_Bit3_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 3, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit3_lb.BackColor = Color.Lime;
            else DOP_Bit3_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 4 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 4 Off 버튼 이벤트--------------------//  
        private void DOP_Bit3_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 3, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit3_lb.BackColor = Color.Silver;
            else DOP_Bit3_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 4 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 5 On 버튼 이벤트--------------------//  
        private void DOP_Bit4_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 4, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit4_lb.BackColor = Color.Lime;
            else DOP_Bit4_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 5 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 5 Off 버튼 이벤트--------------------//  
        private void DOP_Bit4_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 4, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit4_lb.BackColor = Color.Silver;
            else DOP_Bit4_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 5 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 6 On 버튼 이벤트--------------------//  
        private void DOP_Bit5_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 5, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit5_lb.BackColor = Color.Lime;
            else DOP_Bit5_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 6 On 버튼 이벤트--------------------//  

        
        //-------------------디지털 PNP입력 채널 6 Off 버튼 이벤트--------------------//  
        private void DOP_Bit5_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 5, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit5_lb.BackColor = Color.Silver;
            else DOP_Bit5_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 6 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 7 On 버튼 이벤트--------------------//  
        private void DOP_Bit6_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 6, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit6_lb.BackColor = Color.Lime;
            else DOP_Bit6_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 7 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 7 Off 버튼 이벤트--------------------//  
        private void DOP_Bit6_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 6, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit6_lb.BackColor = Color.Silver;
            else DOP_Bit6_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 7 Off 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 8 On 버튼 이벤트--------------------//  
        private void DOP_Bit7_On_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 7, true);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit7_lb.BackColor = Color.Lime;
            else DOP_Bit7_lb.BackColor = Color.Silver;
        }
        //-------------------디지털 PNP입력 채널 8 On 버튼 이벤트--------------------//  


        //-------------------디지털 PNP입력 채널 8 Off 버튼 이벤트--------------------//  
        private void DOP_Bit7_Off_btn_Click(object sender, EventArgs e)
        {
            ValueChanger(5, 7, false);
            GoSerial.SendSerialComm(Digital_Module_Out, Digital_Module_Out.Length);
            if (GoSerial.RcvSerialComm() == true)
                DOP_Bit7_lb.BackColor = Color.Silver;
            else DOP_Bit7_lb.BackColor = Color.Lime;
        }
        //-------------------디지털 PNP입력 채널 8 Off 버튼 이벤트--------------------//  




        //-------------------채널별 디지털 입력 패킷 변환 함수--------------------//  
        private void ValueChanger(int Module_num, int Bit_num, bool Onoff)
        {
            byte[] DO_Value_by = new byte[1] { Digital_Module_Out[Module_num] };
            BitArray DO_Value_bit = new BitArray(DO_Value_by);
            DO_Value_bit[Bit_num] = Onoff;
            DO_Value_bit.CopyTo(DO_Value_by, 0);
            Array.Copy(DO_Value_by, 0, Digital_Module_Out, Module_num, 1);
            byte[] ForCRC = new byte[6] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            Array.Copy(Digital_Module_Out, 0, ForCRC, 0, 6);
            byte[] Cal_CRC = BitConverter.GetBytes(CRC16_GEN.ComputeChecksum(ForCRC));
            Array.Copy(Cal_CRC, 0, Digital_Module_Out, 6, 2);
        }
        //-------------------채널별 디지털 입력 패킷 변환 함수--------------------//  


        //-------------------아날로그 입력 채널 1 버튼 이벤트--------------------//  
        private void AOV_Ch1_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                try
                {
                    int V_val_int = Convert.ToInt32(float.Parse(AOV_Ch1.Text) * 1000);

                    if (V_val_int > 10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd1, 0x27, 0x10, 0xc2, 0xbb };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else if (V_val_int < -10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd1, 0xd8, 0xf0, 0x82, 0xc3 };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else
                    {
                        byte[] V_val_by = BitConverter.GetBytes(V_val_int);
                        byte[] ForCRC = { 0x01, 0x06, 0x07, 0xd1, V_val_by[1], V_val_by[0] };
                        byte[] Cal_CRC = BitConverter.GetBytes(CRC16_GEN.ComputeChecksum(ForCRC));
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd1, V_val_by[1], V_val_by[0], Cal_CRC[0], Cal_CRC[1] };
                        GoSerial.SendSerialComm(Query, Query.Length);

                    }
                    if (GoSerial.RcvSerialComm() == true && V_val_int > 999 || V_val_int < -459)
                        AOV_Bit0_lb.BackColor = Color.Lime;
                    else
                        AOV_Bit0_lb.BackColor = Color.Silver;
                }
                catch
                {
                    MessageBox.Show("Wrong Value, Try again", "Error Message", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        //-------------------아날로그 입력 채널 1 버튼 이벤트--------------------//  


        //-------------------아날로그 입력 채널 2 버튼 이벤트--------------------//  
        private void AOV_Ch2_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                try
                {
                    int V_val_int = Convert.ToInt32(float.Parse(AOV_Ch2.Text) * 1000);

                    if (V_val_int > 10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd2, 0x27, 0x10, 0x32, 0xbb };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else if (V_val_int < -10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd2, 0xd8, 0xf0, 0x72, 0xc3 };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else
                    {
                        byte[] V_val_by = BitConverter.GetBytes(V_val_int);
                        byte[] ForCRC = { 0x01, 0x06, 0x07, 0xd2, V_val_by[1], V_val_by[0] };
                        byte[] Cal_CRC = BitConverter.GetBytes(CRC16_GEN.ComputeChecksum(ForCRC));
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd2, V_val_by[1], V_val_by[0], Cal_CRC[0], Cal_CRC[1] };
                        GoSerial.SendSerialComm(Query, Query.Length);

                    }
                    if (GoSerial.RcvSerialComm() == true && V_val_int > 999 || V_val_int < -459)
                        AOV_Bit1_lb.BackColor = Color.Lime;
                    else
                        AOV_Bit1_lb.BackColor = Color.Silver;
                }
                catch
                {
                    MessageBox.Show("Wrong Value, Try again", "Error Message", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        //-------------------아날로그 입력 채널 2 버튼 이벤트--------------------//  


        //-------------------아날로그 입력 채널 3 버튼 이벤트--------------------//  
        private void AOV_Ch3_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                try
                {
                    int V_val_int = Convert.ToInt32(float.Parse(AOV_Ch3.Text) * 1000);

                    if (V_val_int > 10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd3, 0x27, 0x10, 0x63, 0x7b };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else if (V_val_int < -10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd3, 0xd8, 0xf0, 0x23, 0x03 };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else
                    {
                        byte[] V_val_by = BitConverter.GetBytes(V_val_int);
                        byte[] ForCRC = { 0x01, 0x06, 0x07, 0xd3, V_val_by[1], V_val_by[0] };
                        byte[] Cal_CRC = BitConverter.GetBytes(CRC16_GEN.ComputeChecksum(ForCRC));
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd3, V_val_by[1], V_val_by[0], Cal_CRC[0], Cal_CRC[1] };
                        GoSerial.SendSerialComm(Query, Query.Length);

                    }
                    if (GoSerial.RcvSerialComm() == true && V_val_int > 999 || V_val_int < -459)
                        AOV_Bit2_lb.BackColor = Color.Lime;
                    else
                        AOV_Bit2_lb.BackColor = Color.Silver;
                }
                catch
                {
                    MessageBox.Show("Wrong Value, Try again", "Error Message", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        //-------------------아날로그 입력 채널 3 버튼 이벤트--------------------//  


        //-------------------아날로그 입력 채널 4 버튼 이벤트--------------------//  
        private void AOV_Ch4_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                try
                {
                    int V_val_int = Convert.ToInt32(float.Parse(AOV_Ch4.Text) * 1000);

                    if (V_val_int > 10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd4, 0x27, 0x10, 0xd2, 0xba };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else if (V_val_int < -10000)
                    {
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd4, 0xd8, 0xf0, 0x92, 0xc2 };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    else
                    {
                        byte[] V_val_by = BitConverter.GetBytes(V_val_int);
                        byte[] ForCRC = { 0x01, 0x06, 0x07, 0xd4, V_val_by[1], V_val_by[0] };
                        byte[] Cal_CRC = BitConverter.GetBytes(CRC16_GEN.ComputeChecksum(ForCRC));
                        byte[] Query = new byte[8] { 0x01, 0x06, 0x07, 0xd4, V_val_by[1], V_val_by[0], Cal_CRC[0], Cal_CRC[1] };
                        GoSerial.SendSerialComm(Query, Query.Length);
                    }
                    if (GoSerial.RcvSerialComm() == true && V_val_int > 999 || V_val_int < -459)
                        AOV_Bit3_lb.BackColor = Color.Lime;
                    else
                        AOV_Bit3_lb.BackColor = Color.Silver;
                }
                catch
                {
                    MessageBox.Show("Wrong Value, Try again", "Error Message", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        //-------------------아날로그 입력 채널 4 버튼 이벤트--------------------//  




        private void timer1_Tick(object sender, EventArgs e)
        {
            GoSerial.SendSerialComm(Moudle_Read,Moudle_Read.Length);
            GoSerial.RcvSerialComm();
            Rcv_Packet.Text = GoSerial.Response_String.Replace("-"," ");
            byte[] Digital_Input_N_by = new byte[1];
            byte[] Digital_Input_P_by = new byte[1];

            byte[] Analog_Input_Ch1_by = new byte[2];
            byte[] Analog_Input_Ch2_by = new byte[2];
            byte[] Analog_Input_Ch3_by = new byte[2];
            byte[] Analog_Input_Ch4_by = new byte[2];

            Array.Copy(GoSerial.Response, 3, Digital_Input_N_by, 0, 1);
            Array.Copy(GoSerial.Response, 4, Digital_Input_P_by, 0, 1);
            Array.Copy(GoSerial.Response, 5, Analog_Input_Ch1_by, 1, 1);
            Array.Copy(GoSerial.Response, 6, Analog_Input_Ch1_by, 0, 1);
            Array.Copy(GoSerial.Response, 7, Analog_Input_Ch2_by, 1, 1);
            Array.Copy(GoSerial.Response, 8, Analog_Input_Ch2_by, 0, 1);
            Array.Copy(GoSerial.Response, 9, Analog_Input_Ch3_by, 1, 1);
            Array.Copy(GoSerial.Response, 10, Analog_Input_Ch3_by, 0, 1);
            Array.Copy(GoSerial.Response, 11, Analog_Input_Ch4_by, 1, 1);
            Array.Copy(GoSerial.Response, 12, Analog_Input_Ch4_by, 0, 1);

            BitArray Digital_input_N_bit = new BitArray(Digital_Input_N_by);
            BitArray Digital_input_P_bit = new BitArray(Digital_Input_P_by);
                        
            double AIV_Ch1_db = BitConverter.ToInt16(Analog_Input_Ch1_by, 0) / (double)1000;
            double AIV_Ch2_db = BitConverter.ToInt16(Analog_Input_Ch2_by, 0) / (double)1000;
            double AIV_Ch3_db = BitConverter.ToInt16(Analog_Input_Ch3_by, 0) / (double)1000;
            double AIV_Ch4_db = BitConverter.ToInt16(Analog_Input_Ch4_by, 0) / (double)1000;
            
            AIV_Ch1.Text = AIV_Ch1_db.ToString("F3");
            AIV_Ch2.Text = AIV_Ch2_db.ToString("F3");
            AIV_Ch3.Text = AIV_Ch3_db.ToString("F3");
            AIV_Ch4.Text = AIV_Ch4_db.ToString("F3");

            int AIV_Ch1_int = Convert.ToInt32(float.Parse(AIV_Ch1.Text) * 1000);
            int AIV_Ch2_int = Convert.ToInt32(float.Parse(AIV_Ch2.Text) * 1000);
            int AIV_Ch3_int = Convert.ToInt32(float.Parse(AIV_Ch3.Text) * 1000);
            int AIV_Ch4_int = Convert.ToInt32(float.Parse(AIV_Ch4.Text) * 1000);

            if (GoSerial.RcvSerialComm() == true && AIV_Ch1_int > 1000 || AIV_Ch1_int < -1000)
                AIV_Bit0_lb.BackColor = Color.Lime;
            else AIV_Bit0_lb.BackColor = Color.Silver;
            
            if (GoSerial.RcvSerialComm() == true && AIV_Ch2_int > 1000 || AIV_Ch2_int < -1000)
                AIV_Bit1_lb.BackColor = Color.Lime;
            else AIV_Bit1_lb.BackColor = Color.Silver;
            
            if (GoSerial.RcvSerialComm() == true && AIV_Ch3_int > 1000 || AIV_Ch3_int < -1000)
                AIV_Bit2_lb.BackColor = Color.Lime;
            else AIV_Bit2_lb.BackColor = Color.Silver;
            
            if (GoSerial.RcvSerialComm() == true && AIV_Ch4_int > 1000 || AIV_Ch4_int < -1000)
                AIV_Bit3_lb.BackColor = Color.Lime;
            else AIV_Bit3_lb.BackColor = Color.Silver;



            if (Digital_input_N_bit[0] == true)
            
                DIN_Bit0_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[0] == false) 
            
                DIN_Bit0_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[1] == true)
            
                DIN_Bit1_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[1] == false)
            
                DIN_Bit1_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[2] == true)
            
                DIN_Bit2_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[2] == false)
            
                DIN_Bit2_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[3] == true)
            
                DIN_Bit3_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[3] == false)
            
                DIN_Bit3_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[4] == true)
            
                DIN_Bit4_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[4] == false)
            
                DIN_Bit4_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[5] == true)
            
                DIN_Bit5_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[5] == false)
            
                DIN_Bit5_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[6] == true)
            
                DIN_Bit6_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[6] == false)
            
                DIN_Bit6_lb.BackColor = Color.Silver;
                
            if (Digital_input_N_bit[7] == true)
            
                DIN_Bit7_lb.BackColor = Color.Lime;
                
            else if (Digital_input_N_bit[7] == false)
            
                DIN_Bit7_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[0] == true)
            
                DIP_Bit0_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[0] == false)
            
                DIP_Bit0_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[1] == true)
            
                DIP_Bit1_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[1] == false)
            
                DIP_Bit1_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[2] == true)
            
                DIP_Bit2_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[2] == false)
            
                DIP_Bit2_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[3] == true)
            
                DIP_Bit3_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[3] == false)
            
                DIP_Bit3_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[4] == true)
            
                DIP_Bit4_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[4] == false)
            
                DIP_Bit4_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[5] == true)
            
                DIP_Bit5_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[5] == false)
            
                DIP_Bit5_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[6] == true)
            
                DIP_Bit6_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[6] == false)
            
                DIP_Bit6_lb.BackColor = Color.Silver;
                
            if (Digital_input_P_bit[7] == true)
            
                DIP_Bit7_lb.BackColor = Color.Lime;
                
            else if (Digital_input_P_bit[7] == false)
            
                DIP_Bit7_lb.BackColor = Color.Silver;
            
        }

        
    }
}
